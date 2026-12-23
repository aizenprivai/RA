using System;
using System.Text;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Extracts fenced code proposals from AI responses, renders color-coded
    /// unified diffs natively into a WinUI RichTextBlock, and renders editorial
    /// RA conversation turns (prose + recessed code wells with Copy / Diff actions).
    /// </summary>
    public static class DiffCodeExtractor
    {
        public static string ExtractFirstCodeBlock(string markdown)
        {
            if (string.IsNullOrEmpty(markdown))
            {
                return null;
            }

            int fenceStart = markdown.IndexOf("```", StringComparison.Ordinal);
            if (fenceStart < 0)
            {
                return null;
            }

            int contentStart = markdown.IndexOf('\n', fenceStart + 3);
            if (contentStart < 0)
            {
                return null;
            }
            contentStart++; // Move past opening fence newline

            int fenceEnd = markdown.IndexOf("```", contentStart, StringComparison.Ordinal);
            if (fenceEnd < 0)
            {
                return null;
            }

            string code = markdown.Substring(contentStart, fenceEnd - contentStart);
            if (code.EndsWith("\r\n", StringComparison.Ordinal))
            {
                code = code.Substring(0, code.Length - 2);
            }
            else if (code.EndsWith("\n", StringComparison.Ordinal))
            {
                code = code.Substring(0, code.Length - 1);
            }
            return code;
        }

        public static void RenderColorizedUnifiedDiff(RichTextBlock target, string unifiedDiff)
        {
            if (target == null)
            {
                return;
            }
            target.Blocks.Clear();
            if (string.IsNullOrEmpty(unifiedDiff))
            {
                return;
            }

            Brush hunkBrush = GetBrush("RaVoltBrush");
            Brush addBrush = GetBrush("RaSuccessBrush");
            Brush delBrush = GetBrush("RaDangerBrush");
            Brush headerBrush = GetBrush("RaInfoBrush");
            Brush ctxBrush = GetBrush("RaTextSecondaryBrush");

            string normalized = unifiedDiff.Replace("\r\n", "\n");
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                Paragraph p = new Paragraph();
                Run r = new Run { Text = line };

                if (line.StartsWith("@@", StringComparison.Ordinal))
                {
                    r.Foreground = hunkBrush;
                    r.FontWeight = FontWeights.SemiBold;
                }
                else if (line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("+++", StringComparison.Ordinal))
                {
                    r.Foreground = headerBrush;
                }
                else if (line.StartsWith("+", StringComparison.Ordinal))
                {
                    r.Foreground = addBrush;
                }
                else if (line.StartsWith("-", StringComparison.Ordinal))
                {
                    r.Foreground = delBrush;
                }
                else
                {
                    r.Foreground = ctxBrush;
                }

                p.Inlines.Add(r);
                target.Blocks.Add(p);
            }
        }

        /// <summary>
        /// Parses prose and fenced code blocks into clean editorial blocks inside
        /// the conversation stream (no oversized card box around the whole message).
        /// </summary>
        public static void RenderMessageContent(
            StackPanel container,
            string markdown,
            Action<string> onCopyCode,
            Action<string> onDiffCode)
        {
            if (container == null)
            {
                return;
            }
            container.Children.Clear();
            if (string.IsNullOrEmpty(markdown))
            {
                return;
            }

            Brush primaryBrush = GetBrush("RaTextPrimaryBrush") ?? new SolidColorBrush(Color.FromArgb(255, 242, 244, 248));
            Brush secondaryBrush = GetBrush("RaTextSecondaryBrush") ?? new SolidColorBrush(Color.FromArgb(255, 168, 174, 196));
            Brush mutedBrush = GetBrush("RaTextMutedBrush") ?? new SolidColorBrush(Color.FromArgb(255, 118, 124, 150));
            Brush voltBrush = GetBrush("RaVoltBrush") ?? new SolidColorBrush(Color.FromArgb(255, 181, 255, 0));
            Brush voidBrush = GetBrush("RaVoidBrush") ?? new SolidColorBrush(Color.FromArgb(255, 14, 18, 30));
            Brush rimBrush = GetBrush("RaBorderStrongBrush") ?? new SolidColorBrush(Color.FromArgb(184, 93, 96, 128));
            Brush subtleChipBg = new SolidColorBrush(Color.FromArgb(36, 69, 70, 95));
            FontFamily bodyFont = GetFont("RaBodyFont");
            FontFamily monoFont = GetFont("RaMonoFont");

            string normalized = markdown.Replace("\r\n", "\n");
            int pos = 0;
            while (pos < normalized.Length)
            {
                int fenceOpen = normalized.IndexOf("```", pos, StringComparison.Ordinal);
                if (fenceOpen < 0)
                {
                    string tail = normalized.Substring(pos).Trim('\n');
                    if (!string.IsNullOrWhiteSpace(tail))
                    {
                        AddProseBlock(container, tail, primaryBrush, bodyFont);
                    }
                    break;
                }

                if (fenceOpen > pos)
                {
                    string prose = normalized.Substring(pos, fenceOpen - pos).Trim('\n');
                    if (!string.IsNullOrWhiteSpace(prose))
                    {
                        AddProseBlock(container, prose, primaryBrush, bodyFont);
                    }
                }

                int headerEnd = normalized.IndexOf('\n', fenceOpen + 3);
                if (headerEnd < 0)
                {
                    string rest = normalized.Substring(fenceOpen).Trim();
                    AddProseBlock(container, rest, primaryBrush, bodyFont);
                    break;
                }

                string lang = normalized.Substring(fenceOpen + 3, headerEnd - (fenceOpen + 3)).Trim();
                int fenceClose = normalized.IndexOf("```", headerEnd + 1, StringComparison.Ordinal);
                string code;
                if (fenceClose < 0)
                {
                    code = normalized.Substring(headerEnd + 1).TrimEnd('\n');
                    pos = normalized.Length;
                }
                else
                {
                    code = normalized.Substring(headerEnd + 1, fenceClose - (headerEnd + 1)).TrimEnd('\n');
                    pos = fenceClose + 3;
                    if (pos < normalized.Length && normalized[pos] == '\n')
                    {
                        pos++;
                    }
                }

                AddCodeWell(
                    container,
                    string.IsNullOrEmpty(lang) ? "code" : lang,
                    code,
                    voidBrush,
                    rimBrush,
                    subtleChipBg,
                    secondaryBrush,
                    mutedBrush,
                    voltBrush,
                    primaryBrush,
                    monoFont,
                    onCopyCode,
                    onDiffCode);
            }
        }

        private static void AddProseBlock(StackPanel container, string text, Brush foreground, FontFamily font)
        {
            TextBlock tb = new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontSize = 15.5,
                LineHeight = 24,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            if (font != null)
            {
                tb.FontFamily = font;
            }
            container.Children.Add(tb);
        }

        private static void AddCodeWell(
            StackPanel container,
            string language,
            string code,
            Brush voidBrush,
            Brush rimBrush,
            Brush chipBg,
            Brush secondaryBrush,
            Brush mutedBrush,
            Brush voltBrush,
            Brush primaryBrush,
            FontFamily monoFont,
            Action<string> onCopyCode,
            Action<string> onDiffCode)
        {
            Border well = new Border
            {
                Background = voidBrush,
                BorderBrush = rimBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 6, 0, 6)
            };

            StackPanel root = new StackPanel();

            // Header bar with language badge + inline Copier / Diff actions
            Grid bar = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(40, 69, 70, 95)),
                Padding = new Thickness(12, 6, 8, 6)
            };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock langLabel = new TextBlock
            {
                Text = language.ToUpperInvariant(),
                Foreground = voltBrush,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (monoFont != null)
            {
                langLabel.FontFamily = monoFont;
            }
            bar.Children.Add(langLabel);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            Grid.SetColumn(actions, 1);

            if (onCopyCode != null)
            {
                string capturedCopy = code;
                Button copyBtn = new Button
                {
                    Content = "Copier",
                    Background = chipBg,
                    Foreground = secondaryBrush,
                    BorderBrush = rimBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(10, 3, 10, 3),
                    FontSize = 11.5,
                    UseSystemFocusVisuals = true
                };
                copyBtn.Click += (s, e) => onCopyCode(capturedCopy);
                actions.Children.Add(copyBtn);
            }

            if (onDiffCode != null)
            {
                string capturedDiff = code;
                Button diffBtn = new Button
                {
                    Content = "Diff",
                    Background = chipBg,
                    Foreground = voltBrush,
                    BorderBrush = rimBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(10, 3, 10, 3),
                    FontSize = 11.5,
                    UseSystemFocusVisuals = true
                };
                diffBtn.Click += (s, e) => onDiffCode(capturedDiff);
                actions.Children.Add(diffBtn);
            }

            bar.Children.Add(actions);
            root.Children.Add(bar);

            // Code viewport
            ScrollViewer sv = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(12, 10, 12, 12)
            };
            TextBlock codeText = new TextBlock
            {
                Text = code,
                Foreground = primaryBrush,
                FontSize = 13.5,
                LineHeight = 20,
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.NoWrap
            };
            if (monoFont != null)
            {
                codeText.FontFamily = monoFont;
            }
            sv.Content = codeText;
            root.Children.Add(sv);

            well.Child = root;
            container.Children.Add(well);
        }

        private static Brush GetBrush(string key)
        {
            object val;
            if (Application.Current != null && Application.Current.Resources.TryGetValue(key, out val))
            {
                Brush b = val as Brush;
                if (b != null)
                {
                    return b;
                }
            }
            return null;
        }

        private static FontFamily GetFont(string key)
        {
            object val;
            if (Application.Current != null && Application.Current.Resources.TryGetValue(key, out val))
            {
                return val as FontFamily;
            }
            return null;
        }
    }
}

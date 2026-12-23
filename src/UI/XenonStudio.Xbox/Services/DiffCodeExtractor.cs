using System;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Extracts fenced code proposals from AI responses and renders color-coded
    /// unified diffs natively into a WinUI RichTextBlock.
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

            Brush hunkBrush = GetBrush("XenonAccentBlueBrush");
            Brush addBrush = GetBrush("XenonSuccessBrush");
            Brush delBrush = GetBrush("XenonDangerBrush");
            Brush headerBrush = GetBrush("XenonAccentVioletBrush");
            Brush ctxBrush = GetBrush("XenonTextSecondaryBrush");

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
    }
}

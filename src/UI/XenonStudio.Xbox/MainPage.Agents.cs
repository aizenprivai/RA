using System;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using XenonStudio.Xbox.Services;

namespace XenonStudio.Xbox
{
    public sealed partial class MainPage : Page
    {
        // ---- Ambient Bottom-Right Pulsing Agent Type Squares ----

        private void SetAgentPulseState(bool chatActive, bool codeActive, bool execActive, bool modelActive, string statusLabel = "")
        {
            Brush volt = GetResourceBrush("RaVoltBrush");
            Brush indigo = GetResourceBrush("RaMutedIndigoBrush");

            ApplySingleAgentSquare(AgentSqChat, chatActive, volt, indigo, 0);
            ApplySingleAgentSquare(AgentSqCode, codeActive, volt, indigo, 180);
            ApplySingleAgentSquare(AgentSqExec, execActive, volt, indigo, 360);
            ApplySingleAgentSquare(AgentSqModel, modelActive, volt, indigo, 540);

            if (AgentPulseLabel != null)
            {
                AgentPulseLabel.Text = statusLabel ?? string.Empty;
                AgentPulseLabel.Foreground = (chatActive || codeActive || execActive || modelActive)
                    ? volt
                    : GetResourceBrush("RaTextMutedBrush");
            }
        }

        private void ApplySingleAgentSquare(Border sq, bool active, Brush activeBrush, Brush idleBrush, int delayMs)
        {
            if (sq == null) return;
            sq.Background = active ? activeBrush : idleBrush;
            if (active)
            {
                CompositionEffects.StartPulse(sq, _settings.ReducedMotion, delayMs);
            }
            else
            {
                CompositionEffects.StopPulse(sq, 0.26f);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services.AI
{
    /// <summary>
    /// Central AI router dispatching generation, model listing, and status queries
    /// across RA's registered Cloud (Gemini) and Local (RA-X) providers.
    /// </summary>
    public static class AiRouterService
    {
        private static readonly GeminiAiProvider GeminiProvider = new GeminiAiProvider();
        private static readonly RaxLocalProvider RaxProvider = new RaxLocalProvider();

        public static IAiProvider ResolveProvider(string providerId)
        {
            if (string.Equals(providerId, AiProviderIds.LocalRax, StringComparison.OrdinalIgnoreCase))
            {
                return RaxProvider;
            }
            return GeminiProvider;
        }

        public static IReadOnlyList<IAiProvider> AllProviders()
        {
            return new IAiProvider[] { GeminiProvider, RaxProvider };
        }

        public static Task<AiGenerationResult> ExecuteAsync(
            AiGenerationRequest request,
            Action<string> onDelta,
            CancellationToken ct)
        {
            IAiProvider provider = ResolveProvider(request != null ? request.ProviderId : AiProviderIds.CloudGemini);
            if (request != null && request.StreamingEnabled && onDelta != null)
            {
                return provider.StreamGenerateAsync(request, onDelta, ct);
            }
            return provider.GenerateAsync(request, ct);
        }

        /// <summary>
        /// Builds a clean, token-bounded alternating user/model turn window from a
        /// persisted <see cref="ConversationSession"/>, skipping error or cancellation markers
        /// and excluding the newest user turn (sent separately with optional file attachments).
        /// </summary>
        public static List<AiMessageTurn> BuildHistoryTurns(
            ConversationSession session,
            int maxTurns = 12,
            int maxTotalChars = 24000)
        {
            List<AiMessageTurn> result = new List<AiMessageTurn>();
            if (session == null || session.Turns == null || session.Turns.Count == 0)
            {
                return result;
            }

            List<AiMessageTurn> reversed = new List<AiMessageTurn>();
            int totalChars = 0;

            for (int i = session.Turns.Count - 1; i >= 0 && reversed.Count < maxTurns; i--)
            {
                ConversationTurn t = session.Turns[i];
                if (t == null || string.IsNullOrWhiteSpace(t.Text))
                {
                    continue;
                }
                string txt = t.Text.Trim();
                if (!t.IsUser &&
                    (txt.StartsWith("[Erreur]", StringComparison.Ordinal) ||
                     txt.StartsWith("[Génération annulée", StringComparison.Ordinal) ||
                     txt.StartsWith("[Generation cancelled", StringComparison.Ordinal)))
                {
                    continue;
                }
                if (totalChars + txt.Length > maxTotalChars && reversed.Count > 0)
                {
                    break;
                }
                reversed.Add(new AiMessageTurn
                {
                    Role = t.IsUser ? "user" : "model",
                    Text = txt
                });
                totalChars += txt.Length;
            }

            reversed.Reverse();

            // Merge consecutive identical roles so strict user/model alternation holds.
            for (int i = 0; i < reversed.Count; i++)
            {
                AiMessageTurn cur = reversed[i];
                if (result.Count > 0 && string.Equals(result[result.Count - 1].Role, cur.Role, StringComparison.Ordinal))
                {
                    result[result.Count - 1].Text = result[result.Count - 1].Text + "\n\n" + cur.Text;
                }
                else
                {
                    result.Add(cur);
                }
            }

            // History should begin with a user turn when sent to chat APIs.
            while (result.Count > 0 && !string.Equals(result[0].Role, "user", StringComparison.Ordinal))
            {
                result.RemoveAt(0);
            }

            return result;
        }
    }
}

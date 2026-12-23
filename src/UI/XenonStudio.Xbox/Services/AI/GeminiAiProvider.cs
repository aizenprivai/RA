using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services.AI
{
    /// <summary>
    /// Cloud Google Gemini provider implementing RA's unified <see cref="IAiProvider"/> contract.
    /// </summary>
    public sealed class GeminiAiProvider : IAiProvider
    {
        public string ProviderId
        {
            get { return AiProviderIds.CloudGemini; }
        }

        public string DisplayName
        {
            get { return "Google Gemini (Cloud)"; }
        }

        public bool IsLocal
        {
            get { return false; }
        }

        public async Task<AiProviderStatus> GetStatusAsync(CancellationToken ct)
        {
            bool hasKey = SecretsService.HasSecret(SecretsService.ResourceGemini);
            List<GeminiModelInfo> cached = await GeminiDiscoveryService.LoadCachedModelsAsync();
            return new AiProviderStatus
            {
                ProviderId = ProviderId,
                DisplayName = DisplayName,
                IsLocal = false,
                IsAvailable = hasKey,
                StatusLine = hasKey
                    ? ("Clé prête · " + cached.Count + " modèle(s) en cache")
                    : "Aucune clé API Gemini dans PasswordVault",
                Detail = "generativelanguage.googleapis.com (REST / SSE)"
            };
        }

        public async Task<List<AiModelDescriptor>> ListModelsAsync(CancellationToken ct)
        {
            List<GeminiModelInfo> cached = await GeminiDiscoveryService.LoadCachedModelsAsync();
            List<AiModelDescriptor> list = new List<AiModelDescriptor>();
            for (int i = 0; i < cached.Count; i++)
            {
                GeminiModelInfo m = cached[i];
                list.Add(new AiModelDescriptor
                {
                    ProviderId = ProviderId,
                    ModelId = m.Name,
                    DisplayName = string.IsNullOrEmpty(m.DisplayName) ? m.Name : m.DisplayName,
                    IsLocal = false,
                    IsLoaded = true,
                    InputTokenLimit = m.InputTokenLimit,
                    OutputTokenLimit = m.OutputTokenLimit,
                    Description = m.Description
                });
            }
            return list;
        }

        public async Task<AiGenerationResult> GenerateAsync(AiGenerationRequest request, CancellationToken ct)
        {
            GeminiChatRequest gReq = ToGeminiRequest(request);
            GeminiChatResult gRes = await GeminiChatService.GenerateAsync(gReq, ct);
            return ToAiResult(request != null ? request.Model : string.Empty, gRes);
        }

        public async Task<AiGenerationResult> StreamGenerateAsync(
            AiGenerationRequest request,
            Action<string> onDelta,
            CancellationToken ct)
        {
            GeminiChatRequest gReq = ToGeminiRequest(request);
            GeminiChatResult gRes = await GeminiChatService.StreamGenerateAsync(gReq, onDelta, ct);
            return ToAiResult(request != null ? request.Model : string.Empty, gRes);
        }

        private static GeminiChatRequest ToGeminiRequest(AiGenerationRequest req)
        {
            GeminiChatRequest gReq = new GeminiChatRequest
            {
                Model = req != null ? req.Model : string.Empty,
                Prompt = req != null ? req.Prompt : string.Empty,
                SystemInstruction = req != null ? req.SystemInstruction : string.Empty,
                AgentId = req != null ? req.AgentId : "main",
                Temperature = req != null ? req.Temperature : 0.7,
                MaxOutputTokens = req != null ? req.MaxOutputTokens : 2048,
                UserApprovedContextDisclosure = req != null && req.UserApprovedContextDisclosure
            };

            if (req != null && req.HistoryTurns != null)
            {
                for (int i = 0; i < req.HistoryTurns.Count; i++)
                {
                    AiMessageTurn t = req.HistoryTurns[i];
                    if (t == null || string.IsNullOrWhiteSpace(t.Text)) continue;
                    gReq.HistoryTurns.Add(new GeminiMessageTurn
                    {
                        Role = string.Equals(t.Role, "model", StringComparison.OrdinalIgnoreCase) ? "model" : "user",
                        Text = t.Text
                    });
                }
            }

            if (req != null && req.AttachedFiles != null)
            {
                for (int i = 0; i < req.AttachedFiles.Count; i++)
                {
                    AiFileAttachment f = req.AttachedFiles[i];
                    if (f == null) continue;
                    gReq.AttachedFiles.Add(new GeminiFileContextItem
                    {
                        RelativePath = f.RelativePath,
                        Content = f.Content,
                        ByteSize = f.ByteSize
                    });
                }
            }
            return gReq;
        }

        private static AiGenerationResult ToAiResult(string model, GeminiChatResult r)
        {
            double tps = 0.0;
            if (r.ElapsedMs > 0 && r.CandidatesTokenCount > 0)
            {
                tps = (r.CandidatesTokenCount * 1000.0) / r.ElapsedMs;
            }
            return new AiGenerationResult
            {
                Ok = r.Ok,
                Cancelled = r.Cancelled,
                RequiresContextDisclosure = r.RequiresContextDisclosure,
                DisclosureSummary = r.DisclosureSummary,
                ProviderId = AiProviderIds.CloudGemini,
                Model = model ?? string.Empty,
                ResponseText = r.ResponseText ?? string.Empty,
                FinishReason = r.FinishReason ?? string.Empty,
                PromptTokenCount = r.PromptTokenCount,
                CandidatesTokenCount = r.CandidatesTokenCount,
                TotalTokenCount = r.TotalTokenCount,
                ElapsedMs = r.ElapsedMs,
                TokensPerSecond = tps,
                ErrorMessage = r.ErrorMessage ?? string.Empty
            };
        }
    }
}

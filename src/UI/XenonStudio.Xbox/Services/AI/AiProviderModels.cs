using System.Collections.Generic;

namespace XenonStudio.Xbox.Services.AI
{
    public static class AiProviderIds
    {
        public const string CloudGemini = "cloud_gemini";
        public const string LocalRax = "local_rax";
    }

    public sealed class AiMessageTurn
    {
        public string Role { get; set; } // "user" or "model"
        public string Text { get; set; }
    }

    public sealed class AiFileAttachment
    {
        public string RelativePath { get; set; }
        public string Content { get; set; }
        public int ByteSize { get; set; }
    }

    public sealed class AiGenerationRequest
    {
        public string ProviderId { get; set; } = AiProviderIds.CloudGemini;
        public string Model { get; set; }
        public string Prompt { get; set; }
        public string SystemInstruction { get; set; }
        public string AgentId { get; set; } = "main";
        public double Temperature { get; set; } = 0.7;
        public int MaxOutputTokens { get; set; } = 2048;
        public bool StreamingEnabled { get; set; } = true;
        public bool UserApprovedContextDisclosure { get; set; }
        public List<AiMessageTurn> HistoryTurns { get; set; } = new List<AiMessageTurn>();
        public List<AiFileAttachment> AttachedFiles { get; set; } = new List<AiFileAttachment>();
    }

    public sealed class AiGenerationResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public bool RequiresContextDisclosure { get; set; }
        public string DisclosureSummary { get; set; }
        public string ProviderId { get; set; }
        public string Model { get; set; }
        public string ResponseText { get; set; }
        public string FinishReason { get; set; }
        public long PromptTokenCount { get; set; }
        public long CandidatesTokenCount { get; set; }
        public long TotalTokenCount { get; set; }
        public long ElapsedMs { get; set; }
        public long PrefillMs { get; set; }
        public long DecodeMs { get; set; }
        public double PrefillTokensPerSecond { get; set; }
        public double TokensPerSecond { get; set; }
        public bool GpuUsed { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class AiModelDescriptor
    {
        public string ProviderId { get; set; }
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public bool IsLocal { get; set; }
        public bool IsLoaded { get; set; }
        public ulong SizeBytes { get; set; }
        public long InputTokenLimit { get; set; }
        public long OutputTokenLimit { get; set; }
        public string Description { get; set; }
    }

    public sealed class AiProviderStatus
    {
        public string ProviderId { get; set; }
        public string DisplayName { get; set; }
        public bool IsLocal { get; set; }
        public bool IsAvailable { get; set; }
        public string StatusLine { get; set; }
        public string Detail { get; set; }
    }
}

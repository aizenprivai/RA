using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace XenonStudio.Xbox.Services.AI
{
    /// <summary>
    /// Unified AI provider interface powering RA Chat Mode, Professional Mode,
    /// and future autonomous agent execution across both Cloud (Gemini) and
    /// Local Xbox-native (RA-X) inference engines.
    /// </summary>
    public interface IAiProvider
    {
        string ProviderId { get; }
        string DisplayName { get; }
        bool IsLocal { get; }

        Task<AiProviderStatus> GetStatusAsync(CancellationToken ct);
        Task<List<AiModelDescriptor>> ListModelsAsync(CancellationToken ct);
        Task<AiGenerationResult> GenerateAsync(AiGenerationRequest request, CancellationToken ct);
        Task<AiGenerationResult> StreamGenerateAsync(AiGenerationRequest request, Action<string> onDelta, CancellationToken ct);
    }
}

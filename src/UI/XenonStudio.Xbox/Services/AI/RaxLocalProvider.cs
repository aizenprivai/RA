using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using XenonStudio.Xbox.Interop;

namespace XenonStudio.Xbox.Services.AI
{
    /// <summary>
    /// Xbox-native RA-X Local AI provider.
    /// Scans <c>LocalFolder/models</c> for GGUF files, inspects real GGUF v2/v3 headers
    /// via Rust <c>gguf.inspect_header</c> for Series S App/Game Mode admission, queries
    /// hardware capabilities via <see cref="RaxEngineBridge"/> (<c>rax_probe.dll</c>), and
    /// reports honest execution status until the RA-X-2 transformer runtime is integrated.
    /// </summary>
    public sealed class RaxLocalProvider : IAiProvider
    {
        public const string ModelsFolderName = "models";
        private const uint MaxHeaderReadBytes = 262144; // 256 KB leading GGUF header slice

        public string ProviderId
        {
            get { return AiProviderIds.LocalRax; }
        }

        public string DisplayName
        {
            get { return "RA-X Local (Xbox Native)"; }
        }

        public bool IsLocal
        {
            get { return true; }
        }

        public async Task<AiProviderStatus> GetStatusAsync(CancellationToken ct)
        {
            List<AiModelDescriptor> localModels = await ListModelsAsync(ct);
            RaxProbeReport probe = RaxEngineBridge.RunHardwareProbe();

            string statusLine = probe.Ok
                ? string.Format("D3D12 {0} · {1} MB budget · {2} GGUF", probe.ShaderModel, probe.GpuBudgetMb, localModels.Count)
                : string.Format("Probe RA-X-0 non embarquée · {0} GGUF local", localModels.Count);

            string detail = probe.Ok
                ? string.Format("{0} | UMA={1} CC={2} | DEFAULT {3:0.0} GB/s | RT {4:0.0} µs",
                    probe.AdapterName,
                    probe.IsUma ? "1" : "0",
                    probe.IsCacheCoherentUma ? "1" : "0",
                    probe.DefaultHeapBandwidthGbs,
                    probe.RoundTripMedianUs)
                : (probe.Error ?? "Placez des fichiers .gguf dans LocalState/models/");

            return new AiProviderStatus
            {
                ProviderId = ProviderId,
                DisplayName = DisplayName,
                IsLocal = true,
                IsAvailable = false, // Becomes true once RA-X-2 inference execution lands and loads a model.
                StatusLine = statusLine,
                Detail = detail
            };
        }

        public async Task<List<AiModelDescriptor>> ListModelsAsync(CancellationToken ct)
        {
            List<AiModelDescriptor> models = new List<AiModelDescriptor>();
            try
            {
                StorageFolder local = ApplicationData.Current.LocalFolder;
                IStorageItem item = await local.TryGetItemAsync(ModelsFolderName);
                StorageFolder modelsDir = item as StorageFolder;
                if (modelsDir == null)
                {
                    modelsDir = await local.CreateFolderAsync(ModelsFolderName, CreationCollisionOption.OpenIfExists);
                }

                IReadOnlyList<StorageFile> files = await modelsDir.GetFilesAsync();
                for (int i = 0; i < files.Count; i++)
                {
                    StorageFile f = files[i];
                    if (!f.Name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    BasicProperties props = await f.GetBasicPropertiesAsync();
                    double sizeMb = props.Size / (1024.0 * 1024.0);
                    string desc = string.Format("GGUF local · {0:0.1} Mo", sizeMb);
                    long ctxLimit = 0;

                    try
                    {
                        uint toRead = (uint)Math.Min(props.Size, (ulong)MaxHeaderReadBytes);
                        if (toRead >= 24)
                        {
                            using (IRandomAccessStream stream = await f.OpenReadAsync())
                            using (DataReader reader = new DataReader(stream))
                            {
                                uint loaded = await reader.LoadAsync(toRead);
                                byte[] headerBytes = new byte[loaded];
                                reader.ReadBytes(headerBytes);
                                CoreCallResult inspect = XenonCoreBridge.InspectGgufHeader(headerBytes, props.Size, 4096);
                                JsonObject root;
                                JsonObject rep;
                                if (inspect.Ok && JsonObject.TryParse(inspect.RawJson, out root) && JsonHelpers.TryGetObject(root, "report", out rep))
                                {
                                    string arch = JsonHelpers.GetString(rep, "architecture", "unknown");
                                    long estMb = JsonHelpers.GetInt64(rep, "estimated_runtime_mb");
                                    bool fitsGame = JsonHelpers.GetBool(rep, "fits_xbox_game_mode");
                                    bool fitsApp = JsonHelpers.GetBool(rep, "fits_xbox_app_mode");
                                    string backend = JsonHelpers.GetString(rep, "recommended_backend", "cpu_hybrid");
                                    ctxLimit = JsonHelpers.GetInt64(rep, "context_length");
                                    string fitLabel = fitsApp ? "App+Game OK" : (fitsGame ? "Game Mode (~5 GB) OK" : "Dépasse Series S");
                                    desc = string.Format("{0} · {1:0.1} Mo · ~{2} Mo RAM · {3} · {4}", arch, sizeMb, estMb, fitLabel, backend);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Keep basic file size description if header read fails.
                    }

                    models.Add(new AiModelDescriptor
                    {
                        ProviderId = ProviderId,
                        ModelId = "local:" + f.Name,
                        DisplayName = f.Name,
                        IsLocal = true,
                        IsLoaded = false,
                        SizeBytes = props.Size,
                        InputTokenLimit = ctxLimit,
                        Description = desc
                    });
                }
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("RaxLocalProvider.ListModels", ex.Message);
            }
            return models;
        }

        public Task<AiGenerationResult> GenerateAsync(AiGenerationRequest request, CancellationToken ct)
        {
            return StreamGenerateAsync(request, null, ct);
        }

        public async Task<AiGenerationResult> StreamGenerateAsync(
            AiGenerationRequest request,
            Action<string> onDelta,
            CancellationToken ct)
        {
            AiProviderStatus status = await GetStatusAsync(ct);
            return new AiGenerationResult
            {
                Ok = false,
                Cancelled = false,
                ProviderId = ProviderId,
                Model = request != null ? (request.Model ?? string.Empty) : string.Empty,
                ErrorMessage =
                    "RA-X Local inference runtime (Phase P4.3) n'est pas encore chargé. " +
                    "Statut sonde matérielle : " + status.StatusLine + " (" + status.Detail + "). " +
                    "Basculez sur Cloud Gemini dans le menu '+' ou attendez le jalon RA-X-2."
            };
        }
    }
}

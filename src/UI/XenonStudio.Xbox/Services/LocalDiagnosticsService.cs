using System;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;
using Windows.Storage;
using Windows.System.Profile;

namespace XenonStudio.Xbox.Services
{
    public sealed class DiagnosticsSnapshot
    {
        public string DeviceFamily { get; set; }
        public bool LocalStorageOk { get; set; }
        public string LocalStorageDetail { get; set; }
        public bool PasswordVaultOk { get; set; }
        public string PasswordVaultDetail { get; set; }
        public bool NetworkConnected { get; set; }
        public string NetworkDetail { get; set; }
    }

    /// <summary>
    /// Validates Xbox UWP runtime APIs locally without exposing secrets in logs.
    /// </summary>
    public static class LocalDiagnosticsService
    {
        private const string ProbeFileName = ".xenon_probe";
        private const string LogFileName = "diagnostics.log";

        public static async Task<DiagnosticsSnapshot> CollectAsync()
        {
            DiagnosticsSnapshot snap = new DiagnosticsSnapshot();
            snap.DeviceFamily = AnalyticsInfo.VersionInfo.DeviceFamily;

            // 1. Validate LocalFolder R/W
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile file = await folder.CreateFileAsync(ProbeFileName, CreationCollisionOption.ReplaceExisting);
                string token = "xenon-ok-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                await FileIO.WriteTextAsync(file, token);
                string readBack = await FileIO.ReadTextAsync(file);
                snap.LocalStorageOk = string.Equals(token, readBack, StringComparison.Ordinal);
                snap.LocalStorageDetail = snap.LocalStorageOk ? "R/W verified" : "Readback mismatch";
            }
            catch (Exception ex)
            {
                snap.LocalStorageOk = false;
                snap.LocalStorageDetail = ex.GetType().Name + ": " + ex.Message;
            }

            // 2. Validate PasswordVault availability (never reads/prints secrets)
            try
            {
                PasswordVault vault = new PasswordVault();
                int count = vault.RetrieveAll().Count;
                snap.PasswordVaultOk = true;
                snap.PasswordVaultDetail = string.Format("Ready ({0} stored)", count);
            }
            catch (Exception ex)
            {
                if (ex.HResult == unchecked((int)0x80070490))
                {
                    snap.PasswordVaultOk = true;
                    snap.PasswordVaultDetail = "Ready (0 stored)";
                }
                else
                {
                    snap.PasswordVaultOk = false;
                    snap.PasswordVaultDetail = ex.GetType().Name;
                }
            }

            // 3. Check current network connectivity
            try
            {
                ConnectionProfile profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile != null && profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess)
                {
                    snap.NetworkConnected = true;
                    snap.NetworkDetail = "Internet connected";
                }
                else if (profile != null)
                {
                    snap.NetworkConnected = false;
                    snap.NetworkDetail = profile.GetNetworkConnectivityLevel().ToString();
                }
                else
                {
                    snap.NetworkConnected = false;
                    snap.NetworkDetail = "Offline";
                }
            }
            catch (Exception ex)
            {
                snap.NetworkConnected = false;
                snap.NetworkDetail = ex.GetType().Name;
            }

            return snap;
        }

        public static async Task LogErrorAsync(string context, string message)
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile file = await folder.CreateFileAsync(LogFileName, CreationCollisionOption.OpenIfExists);
                string line = string.Format("[{0:O}] [{1}] {2}{3}", DateTimeOffset.UtcNow, context, message, Environment.NewLine);
                await FileIO.AppendTextAsync(file, line);
            }
            catch
            {
                // Never throw from error logging.
            }
        }

        public static async Task<string> ReadDiagnosticsLogAsync()
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(LogFileName);
                StorageFile file = item as StorageFile;
                if (file == null)
                {
                    return "No diagnostic errors recorded.";
                }
                string text = await FileIO.ReadTextAsync(file);
                return string.IsNullOrWhiteSpace(text) ? "No diagnostic errors recorded." : text;
            }
            catch (Exception ex)
            {
                return "Unable to read diagnostics log: " + ex.Message;
            }
        }

        public static async Task ClearDiagnosticsLogAsync()
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile file = await folder.CreateFileAsync(LogFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, string.Empty);
            }
            catch
            {
                // Safe ignore.
            }
        }
    }
}

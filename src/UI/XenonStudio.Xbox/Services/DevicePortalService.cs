using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Security.Cryptography.Certificates;
using Windows.Storage;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using Windows.Web.Http.Headers;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    public sealed class DevicePortalOpResult<T>
    {
        public bool Ok { get; set; }
        public int StatusCode { get; set; }
        public string Message { get; set; }
        public T Data { get; set; }
    }

    /// <summary>
    /// Optional LAN Xbox Device Portal client.
    /// Restricts self-signed TLS bypass STRICTLY to explicit user opt-in on private LAN IP literals.
    /// Never exposes credentials in logs or history.
    /// </summary>
    public static class DevicePortalService
    {
        private const string HistoryFileName = "device_portal_history.json";
        private const string HistoryBackupName = "device_portal_history.json.bak";
        private const string HistoryTempName = "device_portal_history.json.tmp";
        private const int MaxHistory = 100;
        private static readonly SemaphoreSlim HistoryLock = new SemaphoreSlim(1, 1);

        public static bool IsPrivateLanHost(Uri uri)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(uri.Host, out ip))
            {
                return false;
            }
            if (IPAddress.IsLoopback(ip))
            {
                return true;
            }
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                return b[0] == 10
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 169 && b[1] == 254);
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] b = ip.GetAddressBytes();
                return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
            }
            return false;
        }

        private static bool TryPrepareClient(
            string baseUrl,
            bool allowSelfSigned,
            out Uri baseUri,
            out HttpBaseProtocolFilter filter,
            out HttpClient client,
            out string error)
        {
            baseUri = null;
            filter = null;
            client = null;
            error = string.Empty;

            if (!Uri.TryCreate((baseUrl ?? string.Empty).Trim().TrimEnd('/'), UriKind.Absolute, out baseUri) ||
                (baseUri.Scheme != "https" && baseUri.Scheme != "http"))
            {
                error = "URL Device Portal invalide.";
                return false;
            }

            if (allowSelfSigned && baseUri.Scheme == "https" && !IsPrivateLanHost(baseUri))
            {
                error = "Sécurité : certificat auto-signé autorisé uniquement sur IP LAN privée.";
                return false;
            }

            filter = new HttpBaseProtocolFilter();
            filter.AllowUI = false;
            filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.MostRecent;
            if (allowSelfSigned && baseUri.Scheme == "https" && IsPrivateLanHost(baseUri))
            {
                filter.IgnorableServerCertificateErrors.Add(ChainValidationResult.Untrusted);
                filter.IgnorableServerCertificateErrors.Add(ChainValidationResult.InvalidName);
            }

            client = new HttpClient(filter);
            string user;
            string pass;
            if (SecretsService.TryGetCredential(SecretsService.ResourceDevicePortal, out user, out pass))
            {
                string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                client.DefaultRequestHeaders.Authorization = new HttpCredentialsHeaderValue("Basic", encoded);
            }
            return true;
        }

        private static async Task<string> EnsureCsrfTokenAsync(HttpBaseProtocolFilter filter, HttpClient client, Uri baseUri, CancellationToken ct)
        {
            IReadOnlyList<HttpCookie> cookies = filter.CookieManager.GetCookies(baseUri);
            for (int i = 0; i < cookies.Count; i++)
            {
                if (string.Equals(cookies[i].Name, "CSRF-Token", StringComparison.OrdinalIgnoreCase))
                {
                    return cookies[i].Value;
                }
            }
            using (HttpResponseMessage r = await client.GetAsync(new Uri(baseUri, "/api/os/machinename")).AsTask(ct))
            {
                IReadOnlyList<HttpCookie> updated = filter.CookieManager.GetCookies(baseUri);
                for (int i = 0; i < updated.Count; i++)
                {
                    if (string.Equals(updated[i].Name, "CSRF-Token", StringComparison.OrdinalIgnoreCase))
                    {
                        return updated[i].Value;
                    }
                }
            }
            return string.Empty;
        }

        private static string FormatPortalException(Exception ex)
        {
            if (ex.HResult == unchecked((int)0x80072EFD) || ex.HResult == unchecked((int)0x80072EE7))
            {
                return "Connexion impossible : vérifiez IP/port LAN. Note : Xbox AppContainer bloque parfois le self-loopback vers la même console.";
            }
            return ex.GetType().Name + ": " + ex.Message;
        }

        public static async Task<DevicePortalOpResult<string>> GetMachineNameAsync(string baseUrl, bool allowSelfSigned, CancellationToken ct)
        {
            Uri baseUri;
            HttpBaseProtocolFilter filter;
            HttpClient client;
            string err;
            DevicePortalOpResult<string> res = new DevicePortalOpResult<string>();
            if (!TryPrepareClient(baseUrl, allowSelfSigned, out baseUri, out filter, out client, out err))
            {
                res.Message = err;
                return res;
            }
            Stopwatch sw = Stopwatch.StartNew();
            using (filter)
            using (client)
            {
                try
                {
                    using (HttpResponseMessage resp = await client.GetAsync(new Uri(baseUri, "/api/os/machinename")).AsTask(ct))
                    {
                        sw.Stop();
                        res.StatusCode = (int)resp.StatusCode;
                        string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                        JsonObject obj;
                        if (resp.IsSuccessStatusCode && JsonObject.TryParse(body, out obj))
                        {
                            res.Ok = true;
                            res.Data = JsonHelpers.GetString(obj, "ComputerName", "Xbox");
                            res.Message = "Connecté : " + res.Data + " (" + sw.ElapsedMilliseconds + " ms)";
                        }
                        else
                        {
                            res.Message = "HTTP " + res.StatusCode + " " + resp.ReasonPhrase;
                        }
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    res.Message = FormatPortalException(ex);
                }
            }
            await AppendHistoryAsync(baseUri.Host + ":" + baseUri.Port, "info", string.Empty, res.StatusCode, res.Ok, res.Message, sw.ElapsedMilliseconds);
            return res;
        }

        public static async Task<DevicePortalOpResult<List<DevicePortalPackageInfo>>> ListPackagesAsync(string baseUrl, bool allowSelfSigned, CancellationToken ct)
        {
            Uri baseUri;
            HttpBaseProtocolFilter filter;
            HttpClient client;
            string err;
            DevicePortalOpResult<List<DevicePortalPackageInfo>> res = new DevicePortalOpResult<List<DevicePortalPackageInfo>>
            {
                Data = new List<DevicePortalPackageInfo>()
            };
            if (!TryPrepareClient(baseUrl, allowSelfSigned, out baseUri, out filter, out client, out err))
            {
                res.Message = err;
                return res;
            }
            Stopwatch sw = Stopwatch.StartNew();
            using (filter)
            using (client)
            {
                try
                {
                    using (HttpResponseMessage resp = await client.GetAsync(new Uri(baseUri, "/api/app/packagemanager/packages")).AsTask(ct))
                    {
                        sw.Stop();
                        res.StatusCode = (int)resp.StatusCode;
                        string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                        JsonObject root;
                        JsonArray pkgs;
                        if (resp.IsSuccessStatusCode && JsonObject.TryParse(body, out root) && JsonHelpers.TryGetArray(root, "InstalledPackages", out pkgs))
                        {
                            for (uint i = 0; i < pkgs.Count; i++)
                            {
                                JsonObject p = pkgs.GetObjectAt(i);
                                JsonObject vObj;
                                string ver = string.Empty;
                                if (JsonHelpers.TryGetObject(p, "Version", out vObj))
                                {
                                    ver = JsonHelpers.GetInt32(vObj, "Major") + "." + JsonHelpers.GetInt32(vObj, "Minor") + "." + JsonHelpers.GetInt32(vObj, "Build") + "." + JsonHelpers.GetInt32(vObj, "Revision");
                                }
                                res.Data.Add(new DevicePortalPackageInfo
                                {
                                    Name = JsonHelpers.GetString(p, "Name"),
                                    PackageFullName = JsonHelpers.GetString(p, "PackageFullName"),
                                    PackageRelativeId = JsonHelpers.GetString(p, "PackageRelativeId", "App"),
                                    Version = ver,
                                    CanUninstall = JsonHelpers.GetBool(p, "CanUninstall")
                                });
                            }
                            res.Ok = true;
                            res.Message = res.Data.Count + " application(s) trouvée(s)";
                        }
                        else
                        {
                            res.Message = "HTTP " + res.StatusCode + " " + resp.ReasonPhrase;
                        }
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    res.Message = FormatPortalException(ex);
                }
            }
            await AppendHistoryAsync(baseUri.Host + ":" + baseUri.Port, "apps", string.Empty, res.StatusCode, res.Ok, res.Message, sw.ElapsedMilliseconds);
            return res;
        }

        public static async Task<DevicePortalOpResult<bool>> LaunchOrStopAppAsync(
            string baseUrl,
            bool allowSelfSigned,
            bool launch,
            string packageFullName,
            string appId,
            CancellationToken ct)
        {
            Uri baseUri;
            HttpBaseProtocolFilter filter;
            HttpClient client;
            string err;
            DevicePortalOpResult<bool> res = new DevicePortalOpResult<bool>();
            if (!TryPrepareClient(baseUrl, allowSelfSigned, out baseUri, out filter, out client, out err))
            {
                res.Message = err;
                return res;
            }
            Stopwatch sw = Stopwatch.StartNew();
            string action = launch ? "launch" : "stop";
            using (filter)
            using (client)
            {
                try
                {
                    string csrf = await EnsureCsrfTokenAsync(filter, client, baseUri, ct);
                    string pkgB64 = Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(packageFullName ?? string.Empty)));
                    string path = launch
                        ? "/api/taskmanager/app?appid=" + Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(appId ?? "App"))) + "&package=" + pkgB64
                        : "/api/taskmanager/app?package=" + pkgB64 + "&forcestop=yes";
                    HttpRequestMessage req = new HttpRequestMessage(launch ? HttpMethod.Post : HttpMethod.Delete, new Uri(baseUri, path));
                    if (!string.IsNullOrEmpty(csrf))
                    {
                        req.Headers["X-CSRF-Token"] = csrf;
                    }
                    if (launch)
                    {
                        req.Content = new HttpStringContent(string.Empty);
                    }
                    using (HttpResponseMessage resp = await client.SendRequestAsync(req).AsTask(ct))
                    {
                        sw.Stop();
                        res.StatusCode = (int)resp.StatusCode;
                        res.Ok = resp.IsSuccessStatusCode;
                        res.Data = res.Ok;
                        res.Message = res.Ok ? action + " OK (" + res.StatusCode + ")" : "HTTP " + res.StatusCode + " " + resp.ReasonPhrase;
                    }
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    res.Message = FormatPortalException(ex);
                }
            }
            await AppendHistoryAsync(baseUri.Host + ":" + baseUri.Port, action, packageFullName, res.StatusCode, res.Ok, res.Message, sw.ElapsedMilliseconds);
            return res;
        }

        public static async Task<List<DevicePortalHistoryEntry>> LoadHistoryAsync()
        {
            List<DevicePortalHistoryEntry> primary = await TryReadHistoryAsync(HistoryFileName);
            if (primary != null) return primary;
            List<DevicePortalHistoryEntry> bak = await TryReadHistoryAsync(HistoryBackupName);
            return bak ?? new List<DevicePortalHistoryEntry>();
        }

        private static async Task<List<DevicePortalHistoryEntry>> TryReadHistoryAsync(string name)
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(name);
                StorageFile file = item as StorageFile;
                if (file == null) return null;
                JsonObject root;
                JsonArray arr;
                if (!JsonObject.TryParse(await FileIO.ReadTextAsync(file), out root) || !JsonHelpers.TryGetArray(root, "entries", out arr))
                {
                    return new List<DevicePortalHistoryEntry>();
                }
                List<DevicePortalHistoryEntry> list = new List<DevicePortalHistoryEntry>();
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    list.Add(new DevicePortalHistoryEntry
                    {
                        Id = JsonHelpers.GetString(o, "id"),
                        TimestampUtc = JsonHelpers.GetString(o, "timestamp_utc"),
                        HostPort = JsonHelpers.GetString(o, "host_port"),
                        Action = JsonHelpers.GetString(o, "action"),
                        TargetPackage = JsonHelpers.GetString(o, "target_package"),
                        StatusCode = JsonHelpers.GetInt32(o, "status_code"),
                        Ok = JsonHelpers.GetBool(o, "ok"),
                        Detail = JsonHelpers.GetString(o, "detail"),
                        ElapsedMs = JsonHelpers.GetInt64(o, "elapsed_ms")
                    });
                }
                return list;
            }
            catch
            {
                return null;
            }
        }

        private static async Task AppendHistoryAsync(string hostPort, string action, string target, int code, bool ok, string detail, long ms)
        {
            await HistoryLock.WaitAsync();
            try
            {
                List<DevicePortalHistoryEntry> list = await LoadHistoryAsync();
                list.Add(new DevicePortalHistoryEntry
                {
                    Id = Guid.NewGuid().ToString("N").Substring(0, 8),
                    TimestampUtc = DateTimeOffset.UtcNow.ToString("HH:mm:ss"),
                    HostPort = hostPort ?? string.Empty,
                    Action = action ?? string.Empty,
                    TargetPackage = target ?? string.Empty,
                    StatusCode = code,
                    Ok = ok,
                    Detail = detail ?? string.Empty,
                    ElapsedMs = ms
                });
                JsonObject root = new JsonObject();
                JsonArray arr = new JsonArray();
                int start = list.Count > MaxHistory ? list.Count - MaxHistory : 0;
                for (int i = start; i < list.Count; i++)
                {
                    DevicePortalHistoryEntry e = list[i];
                    JsonObject o = new JsonObject();
                    JsonHelpers.SetSafeString(o, "id", e.Id);
                    JsonHelpers.SetSafeString(o, "timestamp_utc", e.TimestampUtc);
                    JsonHelpers.SetSafeString(o, "host_port", e.HostPort);
                    JsonHelpers.SetSafeString(o, "action", e.Action);
                    JsonHelpers.SetSafeString(o, "target_package", e.TargetPackage);
                    JsonHelpers.SetSafeNumber(o, "status_code", e.StatusCode);
                    o.SetNamedValue("ok", JsonValue.CreateBooleanValue(e.Ok));
                    JsonHelpers.SetSafeString(o, "detail", e.Detail);
                    JsonHelpers.SetSafeNumber(o, "elapsed_ms", e.ElapsedMs);
                    arr.Add(o);
                }
                root.SetNamedValue("entries", arr);
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                StorageFile tmp = await folder.CreateFileAsync(HistoryTempName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(tmp, root.Stringify());
                IStorageItem cur = await folder.TryGetItemAsync(HistoryFileName);
                StorageFile curFile = cur as StorageFile;
                if (curFile != null) await curFile.CopyAsync(folder, HistoryBackupName, NameCollisionOption.ReplaceExisting);
                await tmp.RenameAsync(HistoryFileName, NameCollisionOption.ReplaceExisting);
            }
            catch
            {
                // Non-fatal history failure.
            }
            finally
            {
                HistoryLock.Release();
            }
        }
    }
}

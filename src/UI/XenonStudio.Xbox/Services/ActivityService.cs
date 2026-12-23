using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Storage;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Persistent unified notification &amp; activity timeline stored atomically in LocalFolder.
    /// Never stores credentials, API keys, or sensitive payloads.
    /// </summary>
    public static class ActivityService
    {
        private const string FileName = "xenon_activity.json";
        private const string BackupName = "xenon_activity.json.bak";
        private const string TempName = "xenon_activity.json.tmp";
        private const int MaxEntries = 200;
        private static readonly SemaphoreSlim Lock = new SemaphoreSlim(1, 1);

        public static event EventHandler<ActivityEntry> EntryRecorded;

        public static async Task<List<ActivityEntry>> LoadAsync()
        {
            List<ActivityEntry> list = await TryReadAsync(FileName);
            if (list != null)
            {
                return list;
            }
            List<ActivityEntry> bak = await TryReadAsync(BackupName);
            return bak ?? new List<ActivityEntry>();
        }

        private static async Task<List<ActivityEntry>> TryReadAsync(string name)
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(name);
                StorageFile file = item as StorageFile;
                if (file == null)
                {
                    return null;
                }
                string raw = await FileIO.ReadTextAsync(file);
                JsonObject root;
                if (!JsonObject.TryParse(raw, out root))
                {
                    return null;
                }
                JsonArray arr;
                if (!JsonHelpers.TryGetArray(root, "entries", out arr))
                {
                    return new List<ActivityEntry>();
                }
                List<ActivityEntry> result = new List<ActivityEntry>();
                for (uint i = 0; i < arr.Count; i++)
                {
                    if (arr[(int)i].ValueType != JsonValueType.Object)
                    {
                        continue;
                    }
                    JsonObject obj = arr.GetObjectAt(i);
                    result.Add(new ActivityEntry
                    {
                        Id = JsonHelpers.GetString(obj, "id"),
                        TimestampUtc = JsonHelpers.GetString(obj, "timestamp_utc"),
                        Category = JsonHelpers.GetString(obj, "category", "system"),
                        Severity = JsonHelpers.GetString(obj, "severity", "info"),
                        Title = JsonHelpers.GetString(obj, "title"),
                        Detail = JsonHelpers.GetString(obj, "detail"),
                        IsRead = JsonHelpers.GetBool(obj, "is_read"),
                        ActionTarget = JsonHelpers.GetString(obj, "action_target")
                    });
                }
                return result;
            }
            catch
            {
                return null;
            }
        }

        private static async Task SaveInternalAsync(List<ActivityEntry> entries)
        {
            JsonObject root = new JsonObject();
            JsonArray arr = new JsonArray();
            int start = entries.Count > MaxEntries ? entries.Count - MaxEntries : 0;
            for (int i = start; i < entries.Count; i++)
            {
                ActivityEntry e = entries[i];
                JsonObject o = new JsonObject();
                JsonHelpers.SetSafeString(o, "id", e.Id);
                JsonHelpers.SetSafeString(o, "timestamp_utc", e.TimestampUtc);
                JsonHelpers.SetSafeString(o, "category", e.Category);
                JsonHelpers.SetSafeString(o, "severity", e.Severity);
                JsonHelpers.SetSafeString(o, "title", e.Title);
                JsonHelpers.SetSafeString(o, "detail", e.Detail);
                o.SetNamedValue("is_read", JsonValue.CreateBooleanValue(e.IsRead));
                JsonHelpers.SetSafeString(o, "action_target", e.ActionTarget);
                arr.Add(o);
            }
            root.SetNamedValue("entries", arr);

            StorageFolder folder = ApplicationData.Current.LocalFolder;
            StorageFile tmp = await folder.CreateFileAsync(TempName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tmp, root.Stringify());
            IStorageItem cur = await folder.TryGetItemAsync(FileName);
            StorageFile curFile = cur as StorageFile;
            if (curFile != null)
            {
                await curFile.CopyAsync(folder, BackupName, NameCollisionOption.ReplaceExisting);
            }
            await tmp.RenameAsync(FileName, NameCollisionOption.ReplaceExisting);
        }

        public static async Task<ActivityEntry> RecordAsync(
            string category,
            string severity,
            string title,
            string detail,
            string actionTarget = "")
        {
            ActivityEntry entry = new ActivityEntry
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                TimestampUtc = DateTimeOffset.UtcNow.ToString("HH:mm:ss"),
                Category = category ?? "system",
                Severity = severity ?? "info",
                Title = title ?? string.Empty,
                Detail = detail ?? string.Empty,
                IsRead = false,
                ActionTarget = actionTarget ?? string.Empty
            };

            await Lock.WaitAsync();
            try
            {
                List<ActivityEntry> all = await LoadAsync();
                all.Add(entry);
                await SaveInternalAsync(all);
            }
            catch
            {
                // Activity logging must never crash caller operations.
            }
            finally
            {
                Lock.Release();
            }

            EventHandler<ActivityEntry> handler = EntryRecorded;
            if (handler != null)
            {
                handler(null, entry);
            }
            return entry;
        }

        public static async Task<int> GetUnreadCountAsync()
        {
            List<ActivityEntry> all = await LoadAsync();
            return all.Count(e => !e.IsRead);
        }

        public static async Task MarkAllReadAsync()
        {
            await Lock.WaitAsync();
            try
            {
                List<ActivityEntry> all = await LoadAsync();
                for (int i = 0; i < all.Count; i++)
                {
                    all[i].IsRead = true;
                }
                await SaveInternalAsync(all);
            }
            finally
            {
                Lock.Release();
            }
        }

        public static async Task ClearAsync()
        {
            await Lock.WaitAsync();
            try
            {
                await SaveInternalAsync(new List<ActivityEntry>());
            }
            finally
            {
                Lock.Release();
            }
        }
    }
}

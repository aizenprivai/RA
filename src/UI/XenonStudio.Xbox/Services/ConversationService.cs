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
    /// Persists RA conversation sessions to LocalFolder/ra_conversations.json
    /// using serialized atomic temp-file writes and automatic .bak recovery.
    /// Capped at 40 sessions to keep startup and Xbox memory footprint crisp.
    /// </summary>
    public static class ConversationService
    {
        private const string SessionsFileName = "ra_conversations.json";
        private const string BackupFileName = "ra_conversations.json.bak";
        private const string TempFileName = "ra_conversations.json.tmp";
        private const int MaxSessions = 40;
        private static readonly SemaphoreSlim IoLock = new SemaphoreSlim(1, 1);

        public static ConversationSession CreateNewSession(string projectName, string agentId, string model)
        {
            string now = DateTimeOffset.UtcNow.ToString("O");
            return new ConversationSession
            {
                Id = Guid.NewGuid().ToString("N").Substring(0, 12),
                Title = "Nouvelle session",
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ProjectName = projectName ?? string.Empty,
                AgentId = string.IsNullOrEmpty(agentId) ? "main" : agentId,
                Model = model ?? string.Empty,
                TotalTokens = 0,
                Turns = new List<ConversationTurn>()
            };
        }

        public static async Task<List<ConversationSession>> LoadSessionsAsync()
        {
            await IoLock.WaitAsync();
            try
            {
                List<ConversationSession> primary = await TryReadSessionsAsync(SessionsFileName);
                if (primary != null)
                {
                    return primary;
                }

                List<ConversationSession> backup = await TryReadSessionsAsync(BackupFileName);
                if (backup != null)
                {
                    await LocalDiagnosticsService.LogErrorAsync(
                        "ConversationService.Load",
                        "Recovered conversations from ra_conversations.json.bak.");
                    return backup;
                }

                return new List<ConversationSession>();
            }
            finally
            {
                IoLock.Release();
            }
        }

        public static async Task SaveSessionAsync(ConversationSession session)
        {
            if (session == null || string.IsNullOrWhiteSpace(session.Id))
            {
                return;
            }

            await IoLock.WaitAsync();
            try
            {
                List<ConversationSession> sessions = await TryReadSessionsAsync(SessionsFileName)
                    ?? await TryReadSessionsAsync(BackupFileName)
                    ?? new List<ConversationSession>();

                session.UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O");
                if (string.IsNullOrWhiteSpace(session.CreatedAtUtc))
                {
                    session.CreatedAtUtc = session.UpdatedAtUtc;
                }
                if (string.IsNullOrWhiteSpace(session.Title) || session.Title == "Nouvelle session")
                {
                    ConversationTurn firstUser = session.Turns != null
                        ? session.Turns.FirstOrDefault(t => t.IsUser && !string.IsNullOrWhiteSpace(t.Text))
                        : null;
                    if (firstUser != null)
                    {
                        string compact = firstUser.Text.Replace("\r", " ").Replace("\n", " ").Trim();
                        session.Title = compact.Length > 48 ? compact.Substring(0, 48) + "…" : compact;
                    }
                }

                int existingIdx = -1;
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (string.Equals(sessions[i].Id, session.Id, StringComparison.Ordinal))
                    {
                        existingIdx = i;
                        break;
                    }
                }

                if (existingIdx >= 0)
                {
                    sessions[existingIdx] = session;
                }
                else
                {
                    sessions.Insert(0, session);
                }

                sessions = sessions
                    .OrderByDescending(s => s.UpdatedAtUtc ?? string.Empty, StringComparer.Ordinal)
                    .Take(MaxSessions)
                    .ToList();

                await WriteSessionsAtomicAsync(sessions);
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("ConversationService.Save", ex.Message);
            }
            finally
            {
                IoLock.Release();
            }
        }

        public static async Task DeleteSessionAsync(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return;
            }

            await IoLock.WaitAsync();
            try
            {
                List<ConversationSession> sessions = await TryReadSessionsAsync(SessionsFileName)
                    ?? new List<ConversationSession>();
                int removed = sessions.RemoveAll(s => string.Equals(s.Id, sessionId, StringComparison.Ordinal));
                if (removed > 0)
                {
                    await WriteSessionsAtomicAsync(sessions);
                }
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("ConversationService.Delete", ex.Message);
            }
            finally
            {
                IoLock.Release();
            }
        }

        private static async Task<List<ConversationSession>> TryReadSessionsAsync(string fileName)
        {
            try
            {
                StorageFolder folder = ApplicationData.Current.LocalFolder;
                IStorageItem item = await folder.TryGetItemAsync(fileName);
                StorageFile file = item as StorageFile;
                if (file == null)
                {
                    return null;
                }

                string raw = await FileIO.ReadTextAsync(file);
                JsonArray arr;
                if (!JsonArray.TryParse(raw, out arr))
                {
                    return null;
                }

                List<ConversationSession> list = new List<ConversationSession>();
                for (uint i = 0; i < arr.Count; i++)
                {
                    if (arr[(int)i].ValueType != JsonValueType.Object)
                    {
                        continue;
                    }
                    JsonObject obj = arr.GetObjectAt(i);
                    ConversationSession s = new ConversationSession
                    {
                        Id = JsonHelpers.GetString(obj, "id", string.Empty),
                        Title = JsonHelpers.GetString(obj, "title", "Session"),
                        CreatedAtUtc = JsonHelpers.GetString(obj, "created_at_utc", string.Empty),
                        UpdatedAtUtc = JsonHelpers.GetString(obj, "updated_at_utc", string.Empty),
                        ProjectName = JsonHelpers.GetString(obj, "project_name", string.Empty),
                        AgentId = JsonHelpers.GetString(obj, "agent_id", "main"),
                        Model = JsonHelpers.GetString(obj, "model", string.Empty),
                        TotalTokens = (long)JsonHelpers.GetDouble(obj, "total_tokens", 0),
                        Turns = new List<ConversationTurn>()
                    };

                    if (string.IsNullOrWhiteSpace(s.Id))
                    {
                        continue;
                    }

                    JsonArray turnsArr;
                    if (JsonHelpers.TryGetArray(obj, "turns", out turnsArr))
                    {
                        for (uint j = 0; j < turnsArr.Count; j++)
                        {
                            if (turnsArr[(int)j].ValueType != JsonValueType.Object)
                            {
                                continue;
                            }
                            JsonObject tObj = turnsArr.GetObjectAt(j);
                            s.Turns.Add(new ConversationTurn
                            {
                                Role = JsonHelpers.GetString(tObj, "role", string.Empty),
                                AgentLabel = JsonHelpers.GetString(tObj, "agent_label", string.Empty),
                                Model = JsonHelpers.GetString(tObj, "model", string.Empty),
                                Text = JsonHelpers.GetString(tObj, "text", string.Empty),
                                MetaLine = JsonHelpers.GetString(tObj, "meta_line", string.Empty),
                                Timestamp = JsonHelpers.GetString(tObj, "timestamp", string.Empty),
                                IsUser = JsonHelpers.GetBool(tObj, "is_user", false),
                                HasCodeProposal = JsonHelpers.GetBool(tObj, "has_code_proposal", false)
                            });
                        }
                    }

                    list.Add(s);
                }

                return list
                    .OrderByDescending(s => s.UpdatedAtUtc ?? string.Empty, StringComparer.Ordinal)
                    .ToList();
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("ConversationService.TryRead(" + fileName + ")", ex.Message);
                return null;
            }
        }

        private static async Task WriteSessionsAtomicAsync(List<ConversationSession> sessions)
        {
            JsonArray arr = new JsonArray();
            for (int i = 0; i < sessions.Count; i++)
            {
                ConversationSession s = sessions[i];
                JsonObject obj = new JsonObject();
                JsonHelpers.SetSafeString(obj, "id", s.Id ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "title", s.Title ?? "Session");
                JsonHelpers.SetSafeString(obj, "created_at_utc", s.CreatedAtUtc ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "updated_at_utc", s.UpdatedAtUtc ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "project_name", s.ProjectName ?? string.Empty);
                JsonHelpers.SetSafeString(obj, "agent_id", s.AgentId ?? "main");
                JsonHelpers.SetSafeString(obj, "model", s.Model ?? string.Empty);
                JsonHelpers.SetSafeNumber(obj, "total_tokens", s.TotalTokens);

                JsonArray turnsArr = new JsonArray();
                if (s.Turns != null)
                {
                    for (int j = 0; j < s.Turns.Count; j++)
                    {
                        ConversationTurn t = s.Turns[j];
                        JsonObject tObj = new JsonObject();
                        JsonHelpers.SetSafeString(tObj, "role", t.Role ?? string.Empty);
                        JsonHelpers.SetSafeString(tObj, "agent_label", t.AgentLabel ?? string.Empty);
                        JsonHelpers.SetSafeString(tObj, "model", t.Model ?? string.Empty);
                        JsonHelpers.SetSafeString(tObj, "text", t.Text ?? string.Empty);
                        JsonHelpers.SetSafeString(tObj, "meta_line", t.MetaLine ?? string.Empty);
                        JsonHelpers.SetSafeString(tObj, "timestamp", t.Timestamp ?? string.Empty);
                        tObj.SetNamedValue("is_user", JsonValue.CreateBooleanValue(t.IsUser));
                        tObj.SetNamedValue("has_code_proposal", JsonValue.CreateBooleanValue(t.HasCodeProposal));
                        turnsArr.Add(tObj);
                    }
                }
                obj.SetNamedValue("turns", turnsArr);
                arr.Add(obj);
            }

            StorageFolder folder = ApplicationData.Current.LocalFolder;
            StorageFile tmpFile = await folder.CreateFileAsync(TempFileName, CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(tmpFile, arr.Stringify());

            IStorageItem currentItem = await folder.TryGetItemAsync(SessionsFileName);
            StorageFile currentFile = currentItem as StorageFile;
            if (currentFile != null)
            {
                await currentFile.CopyAsync(folder, BackupFileName, NameCollisionOption.ReplaceExisting);
            }

            await tmpFile.RenameAsync(SessionsFileName, NameCollisionOption.ReplaceExisting);
        }
    }
}

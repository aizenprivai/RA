using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using Windows.Web.Http.Headers;
using XenonStudio.Xbox.Models;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// GitHub REST API &amp; OAuth Device Flow client built strictly with WinRT HttpClient.
    /// Stores tokens exclusively inside PasswordVault and never logs secrets.
    /// </summary>
    public static class GitHubService
    {
        private const string ApiBase = "https://api.github.com";

        private static HttpClient CreateClient(HttpBaseProtocolFilter filter, string token, bool isOAuth)
        {
            filter.AllowUI = false;
            filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.MostRecent;
            HttpClient client = new HttpClient(filter);
            client.DefaultRequestHeaders.UserAgent.Add(new HttpProductInfoHeaderValue("RA-Xbox", "0.4.0"));
            client.DefaultRequestHeaders.Accept.Add(
                new HttpMediaTypeWithQualityHeaderValue(isOAuth ? "application/json" : "application/vnd.github+json"));
            if (!isOAuth)
            {
                client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
                if (!string.IsNullOrEmpty(token))
                {
                    client.DefaultRequestHeaders.Authorization = new HttpCredentialsHeaderValue("Bearer", token);
                }
            }
            return client;
        }

        private static async Task<GitHubApiResult<string>> SendAsync(
            HttpMethod method,
            string url,
            string jsonBody,
            CancellationToken ct)
        {
            GitHubApiResult<string> res = new GitHubApiResult<string>();
            string token = SecretsService.GetSecret(SecretsService.ResourceGitHub);
            if (string.IsNullOrEmpty(token))
            {
                res.Ok = false;
                res.ErrorMessage = "Aucun token GitHub dans PasswordVault.";
                return res;
            }
            try
            {
                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                using (HttpClient client = CreateClient(filter, token, false))
                {
                    HttpRequestMessage req = new HttpRequestMessage(method, new Uri(url));
                    if (!string.IsNullOrEmpty(jsonBody))
                    {
                        req.Content = new HttpStringContent(
                            jsonBody,
                            Windows.Storage.Streams.UnicodeEncoding.Utf8,
                            "application/json");
                    }
                    using (HttpResponseMessage resp = await client.SendRequestAsync(req).AsTask(ct))
                    {
                        res.StatusCode = (int)resp.StatusCode;
                        string rem;
                        if (resp.Headers.TryGetValue("X-RateLimit-Remaining", out rem))
                        {
                            int parsed;
                            if (int.TryParse(rem, out parsed)) res.RateLimitRemaining = parsed;
                        }
                        string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                        if (resp.IsSuccessStatusCode)
                        {
                            res.Ok = true;
                            res.Data = body;
                        }
                        else
                        {
                            res.Ok = false;
                            res.ErrorMessage = ExtractError(body, res.StatusCode, resp.ReasonPhrase);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                res.Ok = false;
                res.ErrorMessage = "Requête GitHub annulée.";
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }
            return res;
        }

        private static string ExtractError(string body, int status, string reason)
        {
            JsonObject obj;
            if (JsonObject.TryParse(body, out obj))
            {
                string msg = JsonHelpers.GetString(obj, "message");
                if (!string.IsNullOrEmpty(msg))
                {
                    return "HTTP " + status + " — " + msg;
                }
            }
            return "HTTP " + status + " " + (reason ?? string.Empty);
        }

        // ---- OAuth Device Flow (Xbox native, no localhost server needed) ----

        public static async Task<GitHubApiResult<GitHubDeviceCodeInfo>> StartDeviceFlowAsync(
            string clientId,
            string scopes,
            CancellationToken ct)
        {
            GitHubApiResult<GitHubDeviceCodeInfo> res = new GitHubApiResult<GitHubDeviceCodeInfo>();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                res.ErrorMessage = "Client ID OAuth GitHub manquant.";
                return res;
            }
            try
            {
                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                using (HttpClient client = CreateClient(filter, null, true))
                {
                    Dictionary<string, string> form = new Dictionary<string, string>
                    {
                        { "client_id", clientId.Trim() },
                        { "scope", string.IsNullOrWhiteSpace(scopes) ? "repo workflow read:user" : scopes.Trim() }
                    };
                    HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://github.com/login/device/code"));
                    req.Content = new HttpFormUrlEncodedContent(form);
                    using (HttpResponseMessage resp = await client.SendRequestAsync(req).AsTask(ct))
                    {
                        res.StatusCode = (int)resp.StatusCode;
                        string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                        JsonObject obj;
                        if (resp.IsSuccessStatusCode && JsonObject.TryParse(body, out obj))
                        {
                            res.Ok = true;
                            res.Data = new GitHubDeviceCodeInfo
                            {
                                DeviceCode = JsonHelpers.GetString(obj, "device_code"),
                                UserCode = JsonHelpers.GetString(obj, "user_code"),
                                VerificationUri = JsonHelpers.GetString(obj, "verification_uri", "https://github.com/login/device"),
                                ExpiresInSeconds = JsonHelpers.GetInt32(obj, "expires_in", 900),
                                IntervalSeconds = Math.Max(5, JsonHelpers.GetInt32(obj, "interval", 5))
                            };
                        }
                        else
                        {
                            res.ErrorMessage = ExtractError(body, res.StatusCode, resp.ReasonPhrase);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }
            return res;
        }

        public static async Task<GitHubApiResult<bool>> PollDeviceFlowTokenAsync(
            string clientId,
            GitHubDeviceCodeInfo codeInfo,
            Action<string> onStatus,
            CancellationToken ct)
        {
            GitHubApiResult<bool> res = new GitHubApiResult<bool>();
            int interval = Math.Max(5, codeInfo.IntervalSeconds);
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, codeInfo.ExpiresInSeconds));

            try
            {
                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                using (HttpClient client = CreateClient(filter, null, true))
                {
                    while (DateTimeOffset.UtcNow < deadline)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(interval), ct);
                        Dictionary<string, string> form = new Dictionary<string, string>
                        {
                            { "client_id", clientId.Trim() },
                            { "device_code", codeInfo.DeviceCode },
                            { "grant_type", "urn:ietf:params:oauth:grant-type:device_code" }
                        };
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, new Uri("https://github.com/login/oauth/access_token"));
                        req.Content = new HttpFormUrlEncodedContent(form);
                        using (HttpResponseMessage resp = await client.SendRequestAsync(req).AsTask(ct))
                        {
                            string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                            JsonObject obj;
                            if (!JsonObject.TryParse(body, out obj))
                            {
                                continue;
                            }
                            string token = JsonHelpers.GetString(obj, "access_token");
                            if (!string.IsNullOrEmpty(token))
                            {
                                SecretsService.SaveSecret(SecretsService.ResourceGitHub, "github-oauth", token);
                                res.Ok = true;
                                res.Data = true;
                                return res;
                            }
                            string err = JsonHelpers.GetString(obj, "error");
                            if (err == "authorization_pending")
                            {
                                if (onStatus != null) onStatus("En attente de validation sur github.com/login/device...");
                            }
                            else if (err == "slow_down")
                            {
                                interval = Math.Max(interval + 5, JsonHelpers.GetInt32(obj, "interval", interval + 5));
                            }
                            else if (err == "expired_token" || err == "access_denied")
                            {
                                res.ErrorMessage = "Autorisation GitHub : " + err;
                                return res;
                            }
                            else if (!string.IsNullOrEmpty(err))
                            {
                                res.ErrorMessage = err;
                                return res;
                            }
                        }
                    }
                    res.ErrorMessage = "Code expiré avant validation.";
                }
            }
            catch (OperationCanceledException)
            {
                res.ErrorMessage = "Authentification OAuth annulée.";
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }
            return res;
        }

        // ---- REST API ----

        public static async Task<GitHubApiResult<GitHubUserInfo>> VerifyAuthAsync(CancellationToken ct)
        {
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, ApiBase + "/user", null, ct);
            GitHubApiResult<GitHubUserInfo> res = new GitHubApiResult<GitHubUserInfo>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                RateLimitRemaining = raw.RateLimitRemaining
            };
            JsonObject obj;
            if (raw.Ok && JsonObject.TryParse(raw.Data, out obj))
            {
                res.Data = new GitHubUserInfo
                {
                    Login = JsonHelpers.GetString(obj, "login"),
                    Name = JsonHelpers.GetString(obj, "name"),
                    HtmlUrl = JsonHelpers.GetString(obj, "html_url")
                };
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubRepoInfo>>> ListReposAsync(CancellationToken ct)
        {
            GitHubApiResult<string> raw = await SendAsync(
                HttpMethod.Get,
                ApiBase + "/user/repos?sort=updated&per_page=25&affiliation=owner,collaborator",
                null,
                ct);
            GitHubApiResult<List<GitHubRepoInfo>> res = new GitHubApiResult<List<GitHubRepoInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubRepoInfo>()
            };
            JsonArray arr;
            if (raw.Ok && JsonArray.TryParse(raw.Data, out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    res.Data.Add(new GitHubRepoInfo
                    {
                        FullName = JsonHelpers.GetString(o, "full_name"),
                        Name = JsonHelpers.GetString(o, "name"),
                        DefaultBranch = JsonHelpers.GetString(o, "default_branch", "main"),
                        IsPrivate = JsonHelpers.GetBool(o, "private"),
                        HtmlUrl = JsonHelpers.GetString(o, "html_url")
                    });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubBranchInfo>>> ListBranchesAsync(string owner, string repo, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/branches?per_page=30";
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubBranchInfo>> res = new GitHubApiResult<List<GitHubBranchInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubBranchInfo>()
            };
            JsonArray arr;
            if (raw.Ok && JsonArray.TryParse(raw.Data, out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    JsonObject commit;
                    string sha = JsonHelpers.TryGetObject(o, "commit", out commit) ? JsonHelpers.GetString(commit, "sha") : string.Empty;
                    res.Data.Add(new GitHubBranchInfo { Name = JsonHelpers.GetString(o, "name"), CommitSha = sha });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubCommitInfo>>> ListCommitsAsync(string owner, string repo, string branch, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/commits?per_page=20&sha=" + Uri.EscapeDataString(branch ?? "main");
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubCommitInfo>> res = new GitHubApiResult<List<GitHubCommitInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubCommitInfo>()
            };
            JsonArray arr;
            if (raw.Ok && JsonArray.TryParse(raw.Data, out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    string sha = JsonHelpers.GetString(o, "sha");
                    if (sha.Length > 7) sha = sha.Substring(0, 7);
                    JsonObject cObj;
                    JsonObject aObj;
                    string msg = string.Empty;
                    string author = string.Empty;
                    string date = string.Empty;
                    if (JsonHelpers.TryGetObject(o, "commit", out cObj))
                    {
                        msg = JsonHelpers.GetString(cObj, "message").Split('\n')[0];
                        if (JsonHelpers.TryGetObject(cObj, "author", out aObj))
                        {
                            author = JsonHelpers.GetString(aObj, "name");
                            date = JsonHelpers.GetString(aObj, "date");
                        }
                    }
                    res.Data.Add(new GitHubCommitInfo { Sha = sha, Message = msg, Author = author, DateIso = date });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubIssueInfo>>> ListIssuesAsync(string owner, string repo, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/issues?state=open&per_page=25";
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubIssueInfo>> res = new GitHubApiResult<List<GitHubIssueInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubIssueInfo>()
            };
            JsonArray arr;
            if (raw.Ok && JsonArray.TryParse(raw.Data, out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    if (o.ContainsKey("pull_request"))
                    {
                        continue; // GitHub issues endpoint returns PRs too.
                    }
                    res.Data.Add(new GitHubIssueInfo
                    {
                        Number = JsonHelpers.GetInt32(o, "number"),
                        Title = JsonHelpers.GetString(o, "title"),
                        State = JsonHelpers.GetString(o, "state")
                    });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<GitHubIssueInfo>> CreateIssueAsync(string owner, string repo, string title, string body, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/issues";
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "title", title);
            JsonHelpers.SetSafeString(payload, "body", body ?? string.Empty);
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Post, url, payload.Stringify(), ct);
            GitHubApiResult<GitHubIssueInfo> res = new GitHubApiResult<GitHubIssueInfo>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage
            };
            JsonObject obj;
            if (raw.Ok && JsonObject.TryParse(raw.Data, out obj))
            {
                res.Data = new GitHubIssueInfo
                {
                    Number = JsonHelpers.GetInt32(obj, "number"),
                    Title = JsonHelpers.GetString(obj, "title"),
                    State = JsonHelpers.GetString(obj, "state")
                };
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubPullRequestInfo>>> ListPullRequestsAsync(string owner, string repo, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/pulls?state=open&per_page=25";
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubPullRequestInfo>> res = new GitHubApiResult<List<GitHubPullRequestInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubPullRequestInfo>()
            };
            JsonArray arr;
            if (raw.Ok && JsonArray.TryParse(raw.Data, out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    JsonObject head;
                    string headRef = JsonHelpers.TryGetObject(o, "head", out head) ? JsonHelpers.GetString(head, "ref") : string.Empty;
                    res.Data.Add(new GitHubPullRequestInfo
                    {
                        Number = JsonHelpers.GetInt32(o, "number"),
                        Title = JsonHelpers.GetString(o, "title"),
                        State = JsonHelpers.GetString(o, "state"),
                        HeadBranch = headRef
                    });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubWorkflowRunInfo>>> ListWorkflowRunsAsync(string owner, string repo, CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/actions/runs?per_page=20";
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubWorkflowRunInfo>> res = new GitHubApiResult<List<GitHubWorkflowRunInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubWorkflowRunInfo>()
            };
            JsonObject root;
            JsonArray runs;
            if (raw.Ok && JsonObject.TryParse(raw.Data, out root) && JsonHelpers.TryGetArray(root, "workflow_runs", out runs))
            {
                for (uint i = 0; i < runs.Count; i++)
                {
                    JsonObject o = runs.GetObjectAt(i);
                    res.Data.Add(new GitHubWorkflowRunInfo
                    {
                        Id = JsonHelpers.GetInt64(o, "id"),
                        Name = JsonHelpers.GetString(o, "name"),
                        Status = JsonHelpers.GetString(o, "status"),
                        Conclusion = JsonHelpers.GetString(o, "conclusion"),
                        HeadBranch = JsonHelpers.GetString(o, "head_branch")
                    });
                }
            }
            return res;
        }

        public static async Task<GitHubApiResult<List<GitHubArtifactInfo>>> ListWorkflowArtifactsAsync(
            string owner,
            string repo,
            long runId,
            CancellationToken ct)
        {
            string url = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) +
                         "/actions/runs/" + runId + "/artifacts?per_page=20";
            GitHubApiResult<string> raw = await SendAsync(HttpMethod.Get, url, null, ct);
            GitHubApiResult<List<GitHubArtifactInfo>> res = new GitHubApiResult<List<GitHubArtifactInfo>>
            {
                Ok = raw.Ok,
                StatusCode = raw.StatusCode,
                ErrorMessage = raw.ErrorMessage,
                Data = new List<GitHubArtifactInfo>()
            };
            JsonObject root;
            JsonArray arr;
            if (raw.Ok && JsonObject.TryParse(raw.Data, out root) && JsonHelpers.TryGetArray(root, "artifacts", out arr))
            {
                for (uint i = 0; i < arr.Count; i++)
                {
                    JsonObject o = arr.GetObjectAt(i);
                    res.Data.Add(new GitHubArtifactInfo
                    {
                        Id = JsonHelpers.GetInt64(o, "id"),
                        Name = JsonHelpers.GetString(o, "name"),
                        SizeBytes = JsonHelpers.GetInt64(o, "size_in_bytes")
                    });
                }
            }
            return res;
        }

        /// <summary>
        /// Downloads a GitHub Actions artifact ZIP into <c>LocalFolder/downloads/</c>
        /// without leaking the GitHub Bearer token across the Azure Blob Storage redirect.
        /// </summary>
        public static async Task<GitHubApiResult<string>> DownloadArtifactZipAsync(
            string owner,
            string repo,
            long artifactId,
            string artifactName,
            CancellationToken ct)
        {
            GitHubApiResult<string> res = new GitHubApiResult<string>();
            string token = SecretsService.GetSecret(SecretsService.ResourceGitHub);
            if (string.IsNullOrEmpty(token))
            {
                res.ErrorMessage = "Aucun token GitHub dans PasswordVault.";
                return res;
            }

            try
            {
                string apiUrl = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) +
                                "/actions/artifacts/" + artifactId + "/zip";
                Uri downloadUri = null;

                using (HttpBaseProtocolFilter filter = new HttpBaseProtocolFilter())
                {
                    filter.AllowAutoRedirect = false;
                    using (HttpClient client = CreateClient(filter, token, false))
                    {
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, new Uri(apiUrl));
                        using (HttpResponseMessage resp = await client.SendRequestAsync(req).AsTask(ct))
                        {
                            res.StatusCode = (int)resp.StatusCode;
                            if (res.StatusCode == 302 || res.StatusCode == 301 || res.StatusCode == 307)
                            {
                                downloadUri = resp.Headers.Location;
                            }
                            else if (!resp.IsSuccessStatusCode)
                            {
                                string body = await resp.Content.ReadAsStringAsync().AsTask(ct);
                                res.ErrorMessage = ExtractError(body, res.StatusCode, resp.ReasonPhrase);
                                return res;
                            }
                        }
                    }
                }

                if (downloadUri == null)
                {
                    res.ErrorMessage = "GitHub n'a pas retourné d'URL de téléchargement signée.";
                    return res;
                }

                // Fetch signed blob URL with a clean unauthenticated client (no Bearer header leaked).
                using (HttpBaseProtocolFilter dlFilter = new HttpBaseProtocolFilter())
                using (HttpClient dlClient = new HttpClient(dlFilter))
                {
                    dlFilter.AllowUI = false;
                    using (HttpResponseMessage dlResp = await dlClient.GetAsync(downloadUri).AsTask(ct))
                    {
                        res.StatusCode = (int)dlResp.StatusCode;
                        if (!dlResp.IsSuccessStatusCode)
                        {
                            res.ErrorMessage = "Téléchargement échoué : HTTP " + res.StatusCode;
                            return res;
                        }

                        Windows.Storage.Streams.IBuffer buf = await dlResp.Content.ReadAsBufferAsync().AsTask(ct);
                        Windows.Storage.StorageFolder local = Windows.Storage.ApplicationData.Current.LocalFolder;
                        Windows.Storage.StorageFolder dlFolder = await local.CreateFolderAsync("downloads", Windows.Storage.CreationCollisionOption.OpenIfExists);
                        string safeName = WorkspaceService.SanitizeSegment(string.IsNullOrWhiteSpace(artifactName) ? "artifact" : artifactName);
                        string fileName = safeName + "_" + artifactId + ".zip";
                        Windows.Storage.StorageFile outFile = await dlFolder.CreateFileAsync(fileName, Windows.Storage.CreationCollisionOption.ReplaceExisting);
                        await Windows.Storage.FileIO.WriteBufferAsync(outFile, buf);

                        res.Ok = true;
                        res.Data = "LocalState/downloads/" + fileName + " (" + (buf.Length / 1024) + " Ko)";
                    }
                }
            }
            catch (OperationCanceledException)
            {
                res.ErrorMessage = "Téléchargement annulé.";
            }
            catch (Exception ex)
            {
                res.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
            }
            return res;
        }

        /// <summary>
        /// AppContainer-native Git commit &amp; push for a single file via GitHub Contents REST API.
        /// Automatically resolves existing blob SHA on the target branch when updating an existing file.
        /// </summary>
        public static async Task<GitHubApiResult<string>> CommitFileAsync(
            string owner,
            string repo,
            string branch,
            string remotePath,
            string content,
            string commitMessage,
            CancellationToken ct)
        {
            GitHubApiResult<string> res = new GitHubApiResult<string>();
            string cleanPath = (remotePath ?? string.Empty).Replace('\\', '/').Trim().TrimStart('/');
            if (string.IsNullOrWhiteSpace(cleanPath) || cleanPath.Contains(".."))
            {
                res.ErrorMessage = "Chemin distant invalide.";
                return res;
            }
            string cleanBranch = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();
            string cleanMsg = string.IsNullOrWhiteSpace(commitMessage) ? ("RA update " + cleanPath) : commitMessage.Trim();

            string encodedPath = string.Join("/", System.Linq.Enumerable.Select(cleanPath.Split('/'), Uri.EscapeDataString));
            string baseUrl = ApiBase + "/repos/" + Uri.EscapeDataString(owner) + "/" + Uri.EscapeDataString(repo) + "/contents/" + encodedPath;

            // 1. Probe existing SHA if the file already exists on the branch.
            string existingSha = null;
            GitHubApiResult<string> probe = await SendAsync(
                HttpMethod.Get,
                baseUrl + "?ref=" + Uri.EscapeDataString(cleanBranch),
                null,
                ct);
            JsonObject existingObj;
            if (probe.Ok && JsonObject.TryParse(probe.Data, out existingObj))
            {
                existingSha = JsonHelpers.GetString(existingObj, "sha", null);
            }

            // 2. PUT updated/created content as base64.
            JsonObject payload = new JsonObject();
            JsonHelpers.SetSafeString(payload, "message", cleanMsg);
            JsonHelpers.SetSafeString(payload, "content", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content ?? string.Empty)));
            JsonHelpers.SetSafeString(payload, "branch", cleanBranch);
            if (!string.IsNullOrEmpty(existingSha))
            {
                JsonHelpers.SetSafeString(payload, "sha", existingSha);
            }

            GitHubApiResult<string> putRes = await SendAsync(HttpMethod.Put, baseUrl, payload.Stringify(), ct);
            res.Ok = putRes.Ok;
            res.StatusCode = putRes.StatusCode;
            res.ErrorMessage = putRes.ErrorMessage;
            res.RateLimitRemaining = putRes.RateLimitRemaining;

            JsonObject putRoot;
            JsonObject commitObj;
            if (putRes.Ok && JsonObject.TryParse(putRes.Data, out putRoot) && JsonHelpers.TryGetObject(putRoot, "commit", out commitObj))
            {
                string sha = JsonHelpers.GetString(commitObj, "sha", string.Empty);
                res.Data = sha.Length > 7 ? sha.Substring(0, 7) : sha;
            }
            return res;
        }
    }
}

using System.Collections.Generic;

namespace XenonStudio.Xbox.Models
{
    public sealed class AppSettings
    {
        public string Language { get; set; } = "fr-FR";
        public string Density { get; set; } = "TV";
        public string WorkspacePreset { get; set; } = "Mission";
        public bool ReducedMotion { get; set; } = false;
        public bool AcrylicEnabled { get; set; } = true;
        public string DevicePortalUrl { get; set; } = string.Empty;
        public bool DevicePortalAllowSelfSignedCert { get; set; } = false;
        public string ActiveWorkspaceId { get; set; } = "default";
        public string ActiveProjectName { get; set; } = "RA-Starter";
        public string ActiveFilePath { get; set; } = string.Empty;
        public string ActiveSection { get; set; } = "projects";
        public string ActiveMode { get; set; } = "chat";
        public string ActiveConversationId { get; set; } = string.Empty;
        public List<string> OpenFilePaths { get; set; } = new List<string>();
        public string SelectedGeminiModel { get; set; } = string.Empty;
        public string ActiveAiProvider { get; set; } = "local_rax";
        public string SelectedLocalModel { get; set; } = string.Empty;
        public string LocalExecutionMode { get; set; } = "auto";
        public int LocalContextLength { get; set; } = 2048;
        public bool AutoLoadLastModelOnStartup { get; set; } = false;
        public bool SplitTerminalOpen { get; set; } = false;
        public string SelectedAgentId { get; set; } = "main";
        public string PermissionPosture { get; set; } = "ask";
        public double GeminiTemperature { get; set; } = 0.7;
        public int GeminiMaxOutputTokens { get; set; } = 2048;
        public string GeminiSystemInstruction { get; set; } = string.Empty;
        public bool GeminiStreamingEnabled { get; set; } = true;
        public string GitHubOAuthClientId { get; set; } = string.Empty;
        public string GitHubOwner { get; set; } = "aizenprivai";
        public string GitHubRepo { get; set; } = "XENON-Studio";
    }

    public sealed class WorkspaceInfo
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public int ProjectCount { get; set; }
    }

    public sealed class ProjectInfo
    {
        public string Name { get; set; }
        public string WorkspaceId { get; set; }
        public int FileCount { get; set; }
    }

    public sealed class WorkspaceFileEntry
    {
        public string RelativePath { get; set; }
        public bool IsDirectory { get; set; }
        public ulong SizeBytes { get; set; }
        public bool IsFavorite { get; set; }

        public string DisplayLabel
        {
            get
            {
                string prefix = IsDirectory ? "[DIR]  " : "[FILE] ";
                string star = IsFavorite ? "★ " : string.Empty;
                return star + prefix + RelativePath;
            }
        }
    }

    public sealed class WorkspaceFileRef
    {
        public string WorkspaceId { get; set; }
        public string ProjectName { get; set; }
        public string RelativePath { get; set; }
        public string LastOpenedUtc { get; set; }
        public string DisplayText
        {
            get { return WorkspaceId + "/" + ProjectName + " · " + RelativePath; }
        }
    }

    public sealed class WorkspaceOpResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; }
        public string NewRelativePath { get; set; }
        public string SafetyCheckpointId { get; set; }
    }

    public sealed class CheckpointInfo
    {
        public string Id { get; set; }
        public string WorkspaceId { get; set; }
        public string ProjectName { get; set; }
        public string RelativePath { get; set; }
        public string CreatedAtUtc { get; set; }
        public ulong SizeBytes { get; set; }
        public string Sha256 { get; set; }
        public string BlobFileName { get; set; }
        public bool HasIntegrityHash { get; set; }

        public string DisplayLabel
        {
            get
            {
                string hashFlag = HasIntegrityHash ? "SHA-256" : "legacy";
                return CreatedAtUtc + " · " + RelativePath + " (" + SizeBytes + " o, " + hashFlag + ")";
            }
        }
    }

    public sealed class EditorTabState
    {
        public string WorkspaceId { get; set; }
        public string ProjectName { get; set; }
        public string RelativePath { get; set; }
        public string DisplayName { get; set; }
        public string Language { get; set; }
        public string Content { get; set; }
        public bool IsDirty { get; set; }
    }

    public sealed class RecoveryDraftInfo
    {
        public string WorkspaceId { get; set; }
        public string ProjectName { get; set; }
        public string RelativePath { get; set; }
        public string Content { get; set; }
        public string SavedAtUtc { get; set; }
    }

    public sealed class SymbolInfoView
    {
        public string Name { get; set; }
        public string Kind { get; set; }
        public int Line { get; set; }
        public int Column { get; set; }
        public int Utf16Start { get; set; }
        public string Parent { get; set; }
        public string Detail { get; set; }

        public string DisplayLabel
        {
            get
            {
                string scope = string.IsNullOrEmpty(Parent) ? string.Empty : Parent + "::";
                return "L" + Line + " · [" + Kind + "] " + scope + Name;
            }
        }
    }

    public sealed class BracketMatchView
    {
        public bool Matched { get; set; }
        public bool Unbalanced { get; set; }
        public string Bracket { get; set; }
        public int OpenUtf16 { get; set; }
        public int CloseUtf16 { get; set; }
        public int OpenLine { get; set; }
        public int CloseLine { get; set; }
    }

    public sealed class FormatCodeResult
    {
        public bool Ok { get; set; }
        public string Formatted { get; set; }
        public bool Changed { get; set; }
        public int LinesModified { get; set; }
    }

    public sealed class DiffComputeResult
    {
        public bool Ok { get; set; }
        public int Added { get; set; }
        public int Removed { get; set; }
        public int Unchanged { get; set; }
        public string Unified { get; set; }
    }

    public sealed class GeminiModelInfo
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public long InputTokenLimit { get; set; }
        public long OutputTokenLimit { get; set; }
        public string Description { get; set; }
    }

    public sealed class GeminiFileContextItem
    {
        public string RelativePath { get; set; }
        public string Content { get; set; }
        public int ByteSize { get; set; }
    }

    public sealed class GeminiMessageTurn
    {
        public string Role { get; set; } // "user" or "model"
        public string Text { get; set; }
    }

    public sealed class GeminiChatRequest
    {
        public string Model { get; set; }
        public string Prompt { get; set; }
        public string SystemInstruction { get; set; }
        public string AgentId { get; set; }
        public double Temperature { get; set; } = 0.7;
        public int MaxOutputTokens { get; set; } = 2048;
        public bool UserApprovedContextDisclosure { get; set; }
        public List<GeminiMessageTurn> HistoryTurns { get; set; } = new List<GeminiMessageTurn>();
        public List<GeminiFileContextItem> AttachedFiles { get; set; } = new List<GeminiFileContextItem>();
    }

    public sealed class GeminiChatResult
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public bool RequiresContextDisclosure { get; set; }
        public string DisclosureSummary { get; set; }
        public string ResponseText { get; set; }
        public string FinishReason { get; set; }
        public long PromptTokenCount { get; set; }
        public long CandidatesTokenCount { get; set; }
        public long TotalTokenCount { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class GeminiHistoryEntry
    {
        public string Id { get; set; }
        public string TimestampUtc { get; set; }
        public string Model { get; set; }
        public string AgentId { get; set; }
        public string Prompt { get; set; }
        public string ResponseText { get; set; }
        public List<string> AttachedRelativePaths { get; set; } = new List<string>();
        public long PromptTokenCount { get; set; }
        public long CandidatesTokenCount { get; set; }
        public long TotalTokenCount { get; set; }
        public long ElapsedMs { get; set; }
        public string FinishReason { get; set; }
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public string ErrorMessage { get; set; }

        public string DisplaySummary
        {
            get
            {
                string st = Ok ? "OK" : (Cancelled ? "Annulé" : "Erreur");
                return "[" + st + "] " + Model + " · " + TotalTokenCount + " tok · " + ElapsedMs + " ms — " + Prompt;
            }
        }
    }

    public sealed class AgentProfileView
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string PillLabel { get; set; }
        public string Role { get; set; }
        public string Status { get; set; }
        public bool Custom { get; set; }
        public bool AdaptiveCoordinator { get; set; }

        public string DisplayLine
        {
            get
            {
                string tag = Custom ? " [perso]" : string.Empty;
                return DisplayName + tag + " (" + Status + ") — " + Role;
            }
        }
    }

    public sealed class TaskViewModel
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string AssignedAgent { get; set; }
        public string Status { get; set; }
        public List<string> DependsOn { get; set; } = new List<string>();
        public List<string> BlockedBy { get; set; } = new List<string>();
        public bool IsBlocked { get; set; }
        public bool IsReady { get; set; }
        public int Priority { get; set; }
        public string Summary { get; set; }

        public string DisplayLine
        {
            get
            {
                string state = IsBlocked ? "bloqué: " + string.Join(", ", BlockedBy) : Status;
                return Id + " [" + state + "] (" + AssignedAgent + ") · " + Title;
            }
        }
    }

    public sealed class PromptTemplateView
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public string TargetAgent { get; set; }
        public string Template { get; set; }
        public bool Builtin { get; set; }
    }

    public sealed class AgentMessageView
    {
        public long Seq { get; set; }
        public string TaskId { get; set; }
        public string FromAgent { get; set; }
        public string ToAgent { get; set; }
        public string Kind { get; set; }
        public string Summary { get; set; }

        public string DisplayLine
        {
            get { return "#" + Seq + " " + FromAgent + " → " + ToAgent + " [" + Kind + "] " + Summary; }
        }
    }

    public sealed class TemplateInfoView
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Language { get; set; }
        public string Description { get; set; }
        public bool CanRunOnXbox { get; set; }
        public string BuildStrategy { get; set; }
    }

    public sealed class TemplateFileItem
    {
        public string RelativePath { get; set; }
        public string Content { get; set; }
    }

    public sealed class SyntaxTokenInfo
    {
        public string Kind { get; set; }
        public int Utf16Start { get; set; }
        public int Utf16Len { get; set; }
    }

    public sealed class StyledTerminalSpan
    {
        public string Text { get; set; }
        public string Tone { get; set; }
    }

    public sealed class TerminalExecResult
    {
        public bool Ok { get; set; }
        public bool Internal { get; set; }
        public string Command { get; set; }
        public string Action { get; set; }
        public string TargetPath { get; set; }
        public string Output { get; set; }
        public List<List<StyledTerminalSpan>> StyledLines { get; set; } = new List<List<StyledTerminalSpan>>();
    }

    public sealed class TerminalSuggestionView
    {
        public string Text { get; set; }
        public string Display { get; set; }
        public string Kind { get; set; }
        public string Description { get; set; }
        public int ReplaceStart { get; set; }
    }

    public sealed class GitHubApiResult<T>
    {
        public bool Ok { get; set; }
        public int StatusCode { get; set; }
        public string ErrorMessage { get; set; }
        public int RateLimitRemaining { get; set; } = -1;
        public T Data { get; set; }
    }

    public sealed class GitHubUserInfo
    {
        public string Login { get; set; }
        public string Name { get; set; }
        public string HtmlUrl { get; set; }
    }

    public sealed class GitHubDeviceCodeInfo
    {
        public string DeviceCode { get; set; }
        public string UserCode { get; set; }
        public string VerificationUri { get; set; }
        public int ExpiresInSeconds { get; set; }
        public int IntervalSeconds { get; set; }
    }

    public sealed class GitHubRepoInfo
    {
        public string FullName { get; set; }
        public string Name { get; set; }
        public string DefaultBranch { get; set; }
        public bool IsPrivate { get; set; }
        public string HtmlUrl { get; set; }
    }

    public sealed class GitHubBranchInfo
    {
        public string Name { get; set; }
        public string CommitSha { get; set; }
    }

    public sealed class GitHubCommitInfo
    {
        public string Sha { get; set; }
        public string Message { get; set; }
        public string Author { get; set; }
        public string DateIso { get; set; }
        public string DisplayLine { get { return Sha + " · " + Message + " (" + Author + ")"; } }
    }

    public sealed class GitHubIssueInfo
    {
        public int Number { get; set; }
        public string Title { get; set; }
        public string State { get; set; }
        public string DisplayLine { get { return "#" + Number + " [" + State + "] " + Title; } }
    }

    public sealed class GitHubPullRequestInfo
    {
        public int Number { get; set; }
        public string Title { get; set; }
        public string State { get; set; }
        public string HeadBranch { get; set; }
        public string DisplayLine { get { return "PR #" + Number + " [" + State + "] " + Title; } }
    }

    public sealed class GitHubWorkflowRunInfo
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string Status { get; set; }
        public string Conclusion { get; set; }
        public string HeadBranch { get; set; }
        public string DisplayLine
        {
            get
            {
                string res = string.IsNullOrEmpty(Conclusion) ? Status : Conclusion;
                return "#" + Id + " [" + res + "] " + Name + " (" + HeadBranch + ")";
            }
        }
    }

    public sealed class GitHubArtifactInfo
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public long SizeBytes { get; set; }
        public string DisplayLine
        {
            get { return Name + " · " + (SizeBytes / 1024) + " Ko (#" + Id + ")"; }
        }
    }

    public sealed class DevicePortalPackageInfo
    {
        public string Name { get; set; }
        public string PackageFullName { get; set; }
        public string PackageRelativeId { get; set; }
        public string Version { get; set; }
        public bool CanUninstall { get; set; }
        public string DisplayLine { get { return Name + " · " + Version + " (" + PackageFullName + ")"; } }
    }

    public sealed class DevicePortalHistoryEntry
    {
        public string Id { get; set; }
        public string TimestampUtc { get; set; }
        public string HostPort { get; set; }
        public string Action { get; set; }
        public string TargetPackage { get; set; }
        public int StatusCode { get; set; }
        public bool Ok { get; set; }
        public string Detail { get; set; }
        public long ElapsedMs { get; set; }
        public string DisplayLine
        {
            get { return TimestampUtc + " [" + (Ok ? "OK" : "ERR") + "] " + Action + " · " + Detail; }
        }
    }

    public sealed class PaletteCommandItem
    {
        public string Id { get; set; }
        public string Category { get; set; }
        public string Title { get; set; }
        public string Shortcut { get; set; }
        public string Tag { get; set; }

        public string DisplayLine
        {
            get
            {
                string sc = string.IsNullOrEmpty(Shortcut) ? string.Empty : "   " + Shortcut;
                return "[" + Category + "] " + Title + sc;
            }
        }
    }

    public sealed class ConversationTurn
    {
        public string Role { get; set; }
        public string AgentLabel { get; set; }
        public string Model { get; set; }
        public string Text { get; set; }
        public string MetaLine { get; set; }
        public string Timestamp { get; set; }
        public bool IsUser { get; set; }
        public bool HasCodeProposal { get; set; }
    }

    public sealed class ConversationSession
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string CreatedAtUtc { get; set; }
        public string UpdatedAtUtc { get; set; }
        public string ProjectName { get; set; }
        public string AgentId { get; set; }
        public string Model { get; set; }
        public long TotalTokens { get; set; }
        public List<ConversationTurn> Turns { get; set; } = new List<ConversationTurn>();

        public string DisplayLine
        {
            get
            {
                string title = string.IsNullOrWhiteSpace(Title) ? "Nouvelle session" : Title;
                int count = Turns != null ? Turns.Count : 0;
                return title + "  · " + count + " msg";
            }
        }
    }

    public sealed class ActivityEntry
    {
        public string Id { get; set; }
        public string TimestampUtc { get; set; }
        public string Category { get; set; }
        public string Severity { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public bool IsRead { get; set; }
        public string ActionTarget { get; set; }
        public string DisplayLine
        {
            get
            {
                string dot = IsRead ? "  " : "● ";
                return dot + "[" + Category + "/" + Severity + "] " + Title + " — " + Detail;
            }
        }
    }
}

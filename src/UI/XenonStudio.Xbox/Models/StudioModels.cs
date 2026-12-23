using System.Collections.Generic;

namespace XenonStudio.Xbox.Models
{
    public sealed class AppSettings
    {
        public string Language { get; set; } = "fr-FR";
        public string Density { get; set; } = "TV";
        public bool AcrylicEnabled { get; set; } = true;
        public string DevicePortalUrl { get; set; } = "https://192.168.1.16:11443";
        public string ActiveWorkspaceId { get; set; } = "default";
        public string ActiveProjectName { get; set; } = "XENON-Starter";
        public string ActiveFilePath { get; set; } = string.Empty;
        public string ActiveSection { get; set; } = "home";
        public List<string> OpenFilePaths { get; set; } = new List<string>();
        public string SelectedGeminiModel { get; set; } = string.Empty;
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

    public sealed class GeminiModelInfo
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public long InputTokenLimit { get; set; }
        public long OutputTokenLimit { get; set; }
        public string Description { get; set; }
    }

    public sealed class AgentProfileView
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string PillLabel { get; set; }
        public string Role { get; set; }
        public bool Custom { get; set; }
        public bool AdaptiveCoordinator { get; set; }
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
}

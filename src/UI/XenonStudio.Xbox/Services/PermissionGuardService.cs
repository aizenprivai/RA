using System;
using System.Threading.Tasks;
using Windows.UI.Xaml.Controls;
using XenonStudio.Xbox.Interop;

namespace XenonStudio.Xbox.Services
{
    public sealed class PermissionEnforcementResult
    {
        public bool Allowed { get; set; }
        public string Decision { get; set; }
        public string Reason { get; set; }
        public bool GrantedGlobalAlways { get; set; }
    }

    /// <summary>
    /// Enforces RA's granular permission policy across all mutating, destructive,
    /// and external workspace operations. Backed by Rust <c>PermissionPolicy</c>
    /// with a safe posture fallback if the native DLL is unavailable.
    /// </summary>
    public static class PermissionGuardService
    {
        public static async Task<PermissionEnforcementResult> EnsureAllowedAsync(
            string kind,
            string target,
            string actionDescription,
            string posture,
            bool isEnglish,
            Func<Task> onPolicyChanged)
        {
            string normalizedKind = (kind ?? string.Empty).Trim().ToLowerInvariant();
            string safeTarget = target ?? string.Empty;

            if (string.Equals(normalizedKind, "credential_access", StringComparison.Ordinal))
            {
                await ActivityService.RecordAsync(
                    "security",
                    "warn",
                    isEnglish ? "Permission denied" : "Permission refusée",
                    "credential_access -> " + safeTarget,
                    "agents");
                return new PermissionEnforcementResult
                {
                    Allowed = false,
                    Decision = "deny",
                    Reason = isEnglish
                        ? "Credential access is always blocked by security policy."
                        : "L'accès aux identifiants est toujours bloqué par la politique de sécurité."
                };
            }

            // Global "always" (autonomous workspace) posture bypasses per-command prompts while keeping credentials hard-blocked.
            if (string.Equals(posture, "always", StringComparison.OrdinalIgnoreCase))
            {
                return new PermissionEnforcementResult
                {
                    Allowed = true,
                    Decision = "allow_always",
                    Reason = string.Empty
                };
            }

            PermissionCheckResult check = XenonCoreBridge.CheckPermission(normalizedKind, safeTarget);
            string decision = check.Ok && !string.IsNullOrEmpty(check.Decision)
                ? check.Decision
                : EvaluateFallbackDecision(normalizedKind, posture);

            if (string.Equals(decision, "allow", StringComparison.OrdinalIgnoreCase))
            {
                return new PermissionEnforcementResult
                {
                    Allowed = true,
                    Decision = "allow",
                    Reason = string.Empty
                };
            }

            if (string.Equals(decision, "deny", StringComparison.OrdinalIgnoreCase))
            {
                string deniedMsg = string.Equals(posture, "readonly", StringComparison.OrdinalIgnoreCase)
                    ? (isEnglish
                        ? "Blocked: Read-only permission posture is active."
                        : "Bloqué : la posture Lecture seule est active.")
                    : (isEnglish
                        ? "Blocked by permission policy (" + normalizedKind + ")."
                        : "Bloqué par la politique de permissions (" + normalizedKind + ").");

                await ActivityService.RecordAsync(
                    "security",
                    "warn",
                    isEnglish ? "Action blocked" : "Action bloquée",
                    normalizedKind + " · " + safeTarget,
                    "agents");

                return new PermissionEnforcementResult
                {
                    Allowed = false,
                    Decision = "deny",
                    Reason = deniedMsg
                };
            }

            // Require explicit interactive approval via Xbox-friendly ContentDialog.
            string body = (actionDescription ?? normalizedKind) +
                "\n\n" +
                (isEnglish ? "Permission : " : "Permission : ") + normalizedKind +
                "\n" +
                (isEnglish ? "Target     : " : "Cible      : ") + (string.IsNullOrEmpty(safeTarget) ? "(active workspace)" : safeTarget);

            ContentDialog dlg = new ContentDialog
            {
                Title = isEnglish ? "Permission required" : "Autorisation requise",
                Content = body,
                PrimaryButtonText = isEnglish ? "Allow once" : "Autoriser une fois",
                SecondaryButtonText = isEnglish ? "Always allow all" : "Tout autoriser (autonome)",
                CloseButtonText = isEnglish ? "Deny" : "Refuser",
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult choice;
            try
            {
                choice = await dlg.ShowAsync();
            }
            catch (Exception ex)
            {
                await LocalDiagnosticsService.LogErrorAsync("PermissionGuard.ShowDialog", ex.Message);
                return new PermissionEnforcementResult
                {
                    Allowed = false,
                    Decision = "deny",
                    Reason = isEnglish
                        ? "Approval dialog could not be displayed."
                        : "Impossible d'afficher la boîte d'autorisation."
                };
            }

            if (choice == ContentDialogResult.Primary)
            {
                XenonCoreBridge.DecidePermission(normalizedKind, "allow_once");
                if (onPolicyChanged != null)
                {
                    await onPolicyChanged();
                }
                return new PermissionEnforcementResult
                {
                    Allowed = true,
                    Decision = "allow_once",
                    Reason = string.Empty
                };
            }

            if (choice == ContentDialogResult.Secondary)
            {
                XenonCoreBridge.ApplyPermissionPosture("session");
                XenonCoreBridge.DecidePermission(normalizedKind, "allow_session");
                if (onPolicyChanged != null)
                {
                    await onPolicyChanged();
                }
                await ActivityService.RecordAsync(
                    "security",
                    "info",
                    isEnglish ? "Autonomous mode enabled (always allow all)" : "Mode autonome activé (tout autoriser)",
                    normalizedKind,
                    "agents");
                return new PermissionEnforcementResult
                {
                    Allowed = true,
                    Decision = "allow_always",
                    GrantedGlobalAlways = true,
                    Reason = string.Empty
                };
            }

            await ActivityService.RecordAsync(
                "security",
                "info",
                isEnglish ? "Action cancelled by user" : "Action refusée par l'utilisateur",
                normalizedKind + " · " + safeTarget,
                "agents");

            return new PermissionEnforcementResult
            {
                Allowed = false,
                Decision = "cancelled",
                Reason = isEnglish
                    ? "Operation cancelled (approval declined)."
                    : "Opération annulée (autorisation refusée)."
            };
        }

        private static string EvaluateFallbackDecision(string kind, string posture)
        {
            if (string.Equals(kind, "read_file", StringComparison.OrdinalIgnoreCase))
            {
                return "allow";
            }
            if (string.Equals(posture, "readonly", StringComparison.OrdinalIgnoreCase))
            {
                return "deny";
            }
            if (string.Equals(posture, "session", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(kind, "modify_file", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(kind, "create_file", StringComparison.OrdinalIgnoreCase)))
            {
                return "allow";
            }
            return "require_approval";
        }
    }
}

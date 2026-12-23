using System;
using System.Collections.Generic;
using Windows.Security.Credentials;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Secure credential storage backed by Windows.Security.Credentials.PasswordVault.
    /// Never writes secrets to disk JSON, settings, or logs.
    /// </summary>
    public static class SecretsService
    {
        public const string ResourceGemini = "XENON.GeminiApiKey";
        public const string ResourceGitHub = "XENON.GitHubToken";
        public const string ResourceDevicePortal = "XENON.DevicePortal";

        public static bool SaveSecret(string resource, string userName, string secretValue)
        {
            if (string.IsNullOrWhiteSpace(resource) || string.IsNullOrEmpty(secretValue))
            {
                return false;
            }
            try
            {
                DeleteSecret(resource);
                PasswordVault vault = new PasswordVault();
                string safeUser = string.IsNullOrWhiteSpace(userName) ? "xenon-user" : userName.Trim();
                vault.Add(new PasswordCredential(resource, safeUser, secretValue));
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string GetSecret(string resource)
        {
            if (string.IsNullOrWhiteSpace(resource))
            {
                return null;
            }
            try
            {
                PasswordVault vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> list = vault.FindAllByResource(resource);
                if (list == null || list.Count == 0)
                {
                    return null;
                }
                PasswordCredential cred = list[0];
                cred.RetrievePassword();
                return cred.Password;
            }
            catch (Exception ex)
            {
                // 0x80070490 = Element not found (no secret stored yet).
                if (ex.HResult == unchecked((int)0x80070490))
                {
                    return null;
                }
                return null;
            }
        }

        public static bool HasSecret(string resource)
        {
            return !string.IsNullOrEmpty(GetSecret(resource));
        }

        public static void DeleteSecret(string resource)
        {
            if (string.IsNullOrWhiteSpace(resource))
            {
                return;
            }
            try
            {
                PasswordVault vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> list = vault.FindAllByResource(resource);
                for (int i = 0; i < list.Count; i++)
                {
                    vault.Remove(list[i]);
                }
            }
            catch
            {
                // Absent entry is safe to ignore.
            }
        }
    }
}

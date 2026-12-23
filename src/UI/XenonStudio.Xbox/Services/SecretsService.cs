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
        public const string ResourceHuggingFace = "XENON.HuggingFaceToken";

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

        public static bool TryGetCredential(string resource, out string userName, out string password)
        {
            userName = string.Empty;
            password = string.Empty;
            if (string.IsNullOrWhiteSpace(resource))
            {
                return false;
            }
            try
            {
                PasswordVault vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> list = vault.FindAllByResource(resource);
                if (list == null || list.Count == 0)
                {
                    return false;
                }
                PasswordCredential cred = list[0];
                cred.RetrievePassword();
                userName = cred.UserName ?? string.Empty;
                password = cred.Password ?? string.Empty;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string GetSecret(string resource)
        {
            string user;
            string pass;
            if (TryGetCredential(resource, out user, out pass))
            {
                return pass;
            }
            return null;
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

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Encrypts the remembered login password with Windows DPAPI, scoped to the current user.
    /// Other platforms return null so the viewer never stores a password in recoverable form.
    /// </summary>
    public static class CredentialProtector
    {
        [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
        public static bool IsAvailable => OperatingSystem.IsWindows();

        public static string? Protect(string password)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(password))
            {
                return null;
            }

            try
            {
                return Convert.ToBase64String(ProtectCore(password));
            }
            catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
            {
                Debug.WriteLine($"Could not protect the login password: {exception}");
                return null;
            }
        }

        public static string? Unprotect(string? protectedPassword)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(protectedPassword))
            {
                return null;
            }

            try
            {
                var bytes = UnprotectCore(protectedPassword);
                return bytes is null ? null : Encoding.UTF8.GetString(bytes);
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException or PlatformNotSupportedException)
            {
                Debug.WriteLine($"Could not unprotect the login password: {exception}");
                return null;
            }
        }

        [SupportedOSPlatform("windows")]
        private static byte[] ProtectCore(string password)
        {
            var clear = Encoding.UTF8.GetBytes(password);
            try
            {
                return ProtectedData.Protect(clear, optionalEntropy: null, DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }

        [SupportedOSPlatform("windows")]
        private static byte[]? UnprotectCore(string protectedPassword)
        {
            var encrypted = Convert.FromBase64String(protectedPassword);
            return ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
        }
    }
}

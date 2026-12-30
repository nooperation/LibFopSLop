using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Protected storage of a system other than Windows, given by the app that runs there.</summary>
    public interface ICredentialVault
    {
        byte[] Protect(byte[] clear);

        byte[] Unprotect(byte[] kept);
    }

    /// <summary>
    /// Encrypts the remembered login password: with Windows DPAPI, scoped to the current user, or with the
    /// <see cref="Vault"/> of the system. Where there is neither it returns null, so the viewer never stores a password in
    /// recoverable form.
    /// </summary>
    public static class CredentialProtector
    {
        /// <summary>Set before the settings are read.</summary>
        public static ICredentialVault? Vault { get; set; }

        public static bool IsAvailable => OperatingSystem.IsWindows() || Vault is not null;

        public static string? Protect(string password)
        {
            if (IsAvailable == false || string.IsNullOrEmpty(password))
            {
                return null;
            }

            var clear = Encoding.UTF8.GetBytes(password);
            try
            {
                return Convert.ToBase64String(OperatingSystem.IsWindows()
                    ? ProtectedData.Protect(clear, optionalEntropy: null, DataProtectionScope.CurrentUser)
                    : Vault!.Protect(clear));
            }
            catch (Exception exception) when (IsTrouble(exception))
            {
                Debug.WriteLine($"Could not protect the login password: {exception}");
                return null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }

        public static string? Unprotect(string? protectedPassword)
        {
            if (IsAvailable == false || string.IsNullOrEmpty(protectedPassword))
            {
                return null;
            }

            try
            {
                var kept = Convert.FromBase64String(protectedPassword);
                var clear = OperatingSystem.IsWindows()
                    ? ProtectedData.Unprotect(kept, optionalEntropy: null, DataProtectionScope.CurrentUser)
                    : Vault!.Unprotect(kept);
                var password = Encoding.UTF8.GetString(clear);
                CryptographicOperations.ZeroMemory(clear);
                return password;
            }
            catch (Exception exception) when (IsTrouble(exception) || exception is FormatException)
            {
                Debug.WriteLine($"Could not unprotect the login password: {exception}");
                return null;
            }
        }

        // What a vault throws is its system's own; a password that cannot be read has to be typed again, whatever the reason
        private static bool IsTrouble(Exception exception) =>
            exception is CryptographicException or PlatformNotSupportedException || (Vault is not null && exception is not OutOfMemoryException);
    }
}

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>
    /// Any program can reach a port of this computer. One that may do something proves that it runs for the same user: it is
    /// told the name of a file only the user can read, and answers with what is in it
    /// (LLScriptEditorWSConnection::writeChallenge, llscripteditorws.cpp).
    /// </summary>
    internal sealed class EditorLinkChallenge : IDisposable
    {
        private readonly string _secret;

        private EditorLinkChallenge(string path, string secret)
        {
            Path = path;
            _secret = secret;
        }

        public string Path { get; }

        public static EditorLinkChallenge Create(string? folder = null)
        {
            Span<byte> random = stackalloc byte[16];
            RandomNumberGenerator.Fill(random);
            var secret = new Guid(random).ToString("D");
            var path = System.IO.Path.Combine(folder ?? System.IO.Path.GetTempPath(), $"sl_script_challenge_{Guid.NewGuid():D}.tmp");
            using (var file = OperatingSystem.IsWindows() ? CreateForUserOnWindows(path) : CreateForUser(path))
            {
                file.Write(Encoding.ASCII.GetBytes(secret));
            }

            return new EditorLinkChallenge(path, secret);
        }

        public bool IsAnsweredBy(string? answer)
        {
            return answer is not null
                && Guid.TryParse(answer.Trim(), out var given)
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given.ToString("D")), Encoding.ASCII.GetBytes(_secret));
        }

        public void Dispose()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The secret is worth nothing once the connection has been let in or closed
            }
        }

        [SupportedOSPlatform("windows")]
        private static FileStream CreateForUserOnWindows(string path)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new IOException("The Windows account has no identifier.");
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.Read | FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.Synchronize, AccessControlType.Allow));
            return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
        }

        [UnsupportedOSPlatform("windows")]
        private static FileStream CreateForUser(string path)
        {
            return new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
    }
}

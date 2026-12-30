using Avalonia.Threading;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Gate for the automation hooks driven by <c>LIBFOPSLOP_VIEWER_TEST_*</c> environment variables
    /// (auto-login, isolated settings file, theme and neighbour overrides). They are always available in
    /// Debug builds. Release builds honour them only when the loopback diagnostics server was explicitly
    /// enabled by environment, so benchmarks can run optimised code; a normally started viewer ignores them.
    /// </summary>
    internal static class ViewerTestHooks
    {
        public static bool Enabled
        {
            get
            {
#if DEBUG
                return true;
#else
                return DiagnosticsHub.IsEnabled == true || DiagnosticsRequestedByEnvironment() == true;
#endif
            }
        }

#if !DEBUG
        // The settings path can be read before DiagnosticsHub.ConfigureFromEnvironment runs.
        private static bool DiagnosticsRequestedByEnvironment()
        {
            return string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIBFOPSLOP_DIAGNOSTICS_PORT")) == false
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LIBFOPSLOP_DIAGNOSTICS")) == false;
        }
#endif

        private const string DigestMark = "test-digest:";

        /// <summary>The test account goes into the sign-in form, and somebody presses the button: for keeping passwords.</summary>
        private static bool IsFormTest => Enabled && Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_FORM") == "1";

        /// <summary>The credential for what <see cref="IsFormTest"/> put into the form; null for every password a person types.</summary>
        internal static LoginCredential? FindFormCredential(string password)
        {
            if (IsFormTest == false || password.StartsWith(DigestMark, StringComparison.Ordinal) == false)
            {
                return null;
            }

            return LoginCredential.FromDigest(Convert.FromBase64String(password[DigestMark.Length..]));
        }

        /// <summary>
        /// Automation hook for the live GUI smoke test and benchmarks (Debug builds, or any build started with the
        /// diagnostics server enabled; see <see cref="ViewerTestHooks"/>). The digest is already password-equivalent,
        /// is read from the process environment, is never displayed, and is only present in local test runs.
        /// </summary>
        /// <param name="suffix">"_2" for the second test account (diagnostics action signInAs).</param>
        internal static void TryAutoLogin(MainViewModel viewModel, string suffix = "", string? startAt = null)
        {
            var user = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_USER" + suffix);
            var digestText = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_DIGEST" + suffix);
            var start = startAt ?? Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_START");
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(digestText))
            {
                return;
            }

            byte[] digest;
            try
            {
                digest = Convert.FromBase64String(digestText);
            }
            catch (FormatException)
            {
                viewModel.Announcer.Announce("The test login digest is not valid base64.", AnnouncementPriority.Assertive);
                return;
            }

            if (digest.Length == 0)
            {
                return;
            }

            if (IsFormTest)
            {
                viewModel.Login.AccountName = user;
                viewModel.Login.Password = DigestMark + digestText;
                viewModel.Login.StartLocation = string.IsNullOrWhiteSpace(start) ? "last" : start;
                return;
            }

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var credential = LoginCredential.FromDigest(digest);
                    await viewModel.ConnectWithCredentialAsync(
                        user,
                        credential,
                        string.IsNullOrWhiteSpace(start) ? "last" : start);
                }
                finally
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(digest);
                }
            }, DispatcherPriority.Background);
        }
    }
}

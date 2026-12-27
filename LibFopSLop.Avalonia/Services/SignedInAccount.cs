using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Marks an account as signed in in this viewer, for other viewers of the same Windows session: signing in once more would
    /// end this one's session, so a shortcut to the account brings this window to the front instead.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal sealed class SignedInAccount : IDisposable
    {
        private readonly EventWaitHandle _asked;
        private readonly RegisteredWaitHandle _wait;

        /// <param name="account">The account name in any spelling.</param>
        /// <param name="asked">Called on a pool thread when another viewer was started for the account.</param>
        public SignedInAccount(string account, Action asked)
        {
            _asked = new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(account));
            _wait = ThreadPool.RegisterWaitForSingleObject(_asked, (_, _) => asked(), null, Timeout.Infinite, executeOnlyOnce: false);
        }

        /// <summary>Whether a viewer of this Windows session, this one or another, is signed in to the account.</summary>
        public static bool IsOpen(string account)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(NameFor(account), out var mark) == false)
                {
                    return false;
                }

                mark.Dispose();
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Asks the viewer that is signed in to the account to come to the front.</summary>
        /// <returns>False when there is none.</returns>
        public static bool BringToFront(string account)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(NameFor(account), out var asked) == false)
                {
                    return false;
                }

                using (asked)
                {
                    // The click made this process the one that may come to the front; pass that on
                    AllowSetForegroundWindow(-1);
                    return asked.Set();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public void Dispose()
        {
            _wait.Unregister(null);
            _asked.Dispose();
        }

        /// <summary>The names of these are open to every program, so the account is not written out.</summary>
        internal static string NameFor(string account) =>
            @"Local\LibFopSLop.Account." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SavedAccount.Key(account).ToLowerInvariant())), 0, 16);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int processId);
    }
}

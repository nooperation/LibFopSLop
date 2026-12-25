using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The grid's questions at sign-in, and the proof of an answered multi-factor challenge.</summary>
    public sealed partial class MainViewModel
    {
        private readonly Dictionary<string, string> _multifactorHashes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Puts a question of the grid to the user; null when the user gives up. Set by the window.</summary>
        public Func<SignInQuestion, Task<SignInAnswer?>>? AskSignInQuestionAsync { get; set; }

        /// <summary>Whether "Remember this computer" can be offered: what it keeps needs protected storage.</summary>
        public static bool CanRememberComputer => CredentialProtector.IsAvailable;

        private async Task SignInAsync(string accountName, bool mayAsk, Func<LoginAnswers, Task> connect)
        {
            var hash = MultifactorHashFor(accountName);
            if (mayAsk == false || AskSignInQuestionAsync is not { } ask)
            {
                await connect(new LoginAnswers { MultifactorHash = hash }).ConfigureAwait(true);
                KeepMultifactorHash(accountName, remembersComputer: null);
                return;
            }

            var remembers = await SignInDialogue.RunAsync(hash, connect, async question =>
            {
                DiagnosticsHub.Record("sign-in", "The grid asked a question.", new { kind = question.Kind.ToString() });
                return await ask(question).ConfigureAwait(true);
            }).ConfigureAwait(true);
            KeepMultifactorHash(accountName, remembers);
        }

        private string MultifactorHashFor(string accountName)
        {
            if (_multifactorHashes.TryGetValue(accountName, out var hash))
            {
                return hash;
            }

            return _settings.ProtectedMultifactorHashes.TryGetValue(AccountKey(accountName), out var stored)
                ? CredentialProtector.Unprotect(stored) ?? string.Empty
                : string.Empty;
        }

        /// <summary>
        /// Keeps the hash the grid sent (LLLoginInstance::saveMFAHash, :577-595): for this run always, and on disk when the
        /// user wants this computer remembered. Null leaves that choice as it was.
        /// </summary>
        private void KeepMultifactorHash(string accountName, bool? remembersComputer)
        {
            if (_session.Client?.MultifactorHash is not { Length: > 0 } hash)
            {
                return;
            }

            _multifactorHashes[accountName] = hash;
            var key = AccountKey(accountName);
            var isKept = _settings.RememberAccount && (remembersComputer ?? _settings.ProtectedMultifactorHashes.ContainsKey(key));
            if (isKept && CredentialProtector.Protect(hash) is { } stored)
            {
                _settings.ProtectedMultifactorHashes[key] = stored;
            }
            else if (_settings.ProtectedMultifactorHashes.Remove(key) == false)
            {
                return;
            }

            _settings.Save();
        }

        private static string AccountKey(string accountName) => accountName.Trim().ToLowerInvariant();
    }
}

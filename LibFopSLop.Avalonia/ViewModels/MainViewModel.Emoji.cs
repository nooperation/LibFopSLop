using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Emoji picker state: recently/frequently used emoji kept per account (emoji_floater_state).</summary>
    public sealed partial class MainViewModel
    {
        private EmojiUsageState? _emojiUsage;
        private string? _emojiUsageAccount;

        /// <summary>Asks the window to open the emoji picker for "chat" (conversation composer) or "world" (nearby bar).</summary>
        public event EventHandler<string>? EmojiPickerRequested;

        public void RequestEmojiPicker(string target) => EmojiPickerRequested?.Invoke(this, target);

        public EmojiUsageState EmojiUsage
        {
            get
            {
                var account = _settings.PathAccountName ?? string.Empty;
                if (_emojiUsage is null || _emojiUsageAccount != account)
                {
                    _emojiUsageAccount = account;
                    _emojiUsage = EmojiUsageState.Parse(ReadEmojiUsage(account));
                }

                return _emojiUsage;
            }
        }

        /// <summary>
        /// Counts every emoji in a sent message as used (LLFloaterIMSessionTab::updateUsedEmojis,
        /// llfloaterimsessiontab.cpp:691, called from nearby and IM sends). ASCII-only text returns at once.
        /// </summary>
        public void RecordUsedEmojis(string text)
        {
            if (text.AsSpan().ContainsAnyExceptInRange('\0', '\u007f'))
            {
                var dictionary = EmojiDictionary.Instance;
                var used = false;
                foreach (var rune in text.EnumerateRunes())
                {
                    if (rune.Value >= 0x80 && dictionary.TryGetByCodePoint(rune.Value, out _))
                    {
                        EmojiUsage.Use(rune.Value);
                        used = true;
                    }
                }

                if (used)
                {
                    SaveEmojiUsage();
                }
            }
        }

        public void SaveEmojiUsage()
        {
            if (_emojiUsage is null || string.IsNullOrWhiteSpace(_emojiUsageAccount))
            {
                return;
            }

            try
            {
                var directory = ViewerPaths.AccountDirectory(_emojiUsageAccount);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, EmojiUsageState.FileName), _emojiUsage.Serialize());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("emoji-picker", "Emoji usage could not be saved.", new { exception.Message });
            }
        }

        private static string? ReadEmojiUsage(string account)
        {
            if (string.IsNullOrWhiteSpace(account))
            {
                return null;
            }

            try
            {
                var path = Path.Combine(ViewerPaths.AccountDirectory(account), EmojiUsageState.FileName);
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}

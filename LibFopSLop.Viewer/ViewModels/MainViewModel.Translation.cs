using System.Globalization;
using System.Text;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Translates chat lines, by itself or when asked (TranslateChat, llviewermessage.cpp:2577, llimview.cpp:1809).</summary>
    public sealed partial class MainViewModel
    {
        private const int MostWaitingTranslations = 20;
        private const int MostKnownTranslations = 200;
        private static readonly TimeSpan TranslationPause = TimeSpan.FromMinutes(1);
        private readonly SemaphoreSlim _translationSlots = new(3);
        private readonly Dictionary<string, ChatTranslation> _knownTranslations = new(StringComparer.Ordinal);
        private ChatTranslator? _translator;
        private ChatTranslationAccount _translationAccount = new(ChatTranslationService.None, string.Empty, "en");
        private long _translationPausedUntil;
        private int _waitingTranslations;

        public bool CanTranslateChat => _translationAccount.IsComplete;

        public string TranslationLanguageName => ChatTranslator.NameOf(_translationAccount.Language);

        /// <summary>The language to translate into: the one chosen, or that of the computer when it is on the list.</summary>
        internal static string ResolveTranslationLanguage(string chosen, CultureInfo culture)
        {
            if (ChatTranslator.Languages.Any(language => language.Code == chosen))
            {
                return chosen;
            }

            var own = culture.TwoLetterISOLanguageName;
            if (own == "zh")
            {
                return culture.Name.Contains("Hant", StringComparison.Ordinal) || culture.Name is "zh-TW" or "zh-HK" or "zh-MO" ? "zh-Hant" : "zh-Hans";
            }

            return ChatTranslator.Languages.Any(language => language.Code == own) ? own : "en";
        }

        private void ApplyTranslation()
        {
            var account = new ChatTranslationAccount(
                _settings.ChatTranslationService,
                CredentialProtector.Unprotect(_settings.ProtectedChatTranslationKey) ?? string.Empty,
                ResolveTranslationLanguage(_settings.ChatTranslationLanguage, CultureInfo.CurrentUICulture),
                _settings.ChatTranslationAddress,
                _settings.ChatTranslationRegion);
            if (account == _translationAccount)
            {
                return;
            }

            _translationAccount = account;
            _translationPausedUntil = 0;
            _knownTranslations.Clear();
            OnPropertyChanged(nameof(CanTranslateChat));
            OnPropertyChanged(nameof(TranslationLanguageName));
        }

        /// <summary>Whether the user wants a line like this translated without asking.</summary>
        internal static bool IsTranslatedByItself(ChatMessage message, ViewerSettings settings) =>
            settings.TranslateChat
            && message.IsOwn == false
            && message.IsHistory == false
            && message.SenderKind switch
            {
                ChatSenderKind.Agent => message.Kind is ChatMessageKind.Nearby or ChatMessageKind.Whisper or ChatMessageKind.Shout
                        or ChatMessageKind.Group or ChatMessageKind.Conference
                    || (message.Kind == ChatMessageKind.Direct && settings.TranslateInstantMessages),
                ChatSenderKind.Object => settings.TranslateObjectChat && message.Kind is ChatMessageKind.Nearby or ChatMessageKind.Whisper or ChatMessageKind.Shout,
                _ => false,
            };

        /// <summary>
        /// What is sent of a line: links by the text they are shown with, so that no ids leave and names are not translated.
        /// Empty when there is nothing to translate.
        /// </summary>
        internal static string TranslatableText(ChatMessage message, ISlUrlNameSource? names)
        {
            var text = message.MessageText;
            var sent = new StringBuilder();
            var words = new StringBuilder();
            var cursor = 0;
            foreach (var link in message.Links)
            {
                sent.Append(text, cursor, link.Start - cursor);
                words.Append(text, cursor, link.Start - cursor);
                sent.Append(SlUrlMatcher.ResolveLabel(link, names));
                cursor = link.End;
            }

            sent.Append(text, cursor, text.Length - cursor);
            words.Append(text, cursor, text.Length - cursor);
            return words.ToString().Any(char.IsLetter) ? sent.ToString().Trim() : string.Empty;
        }

        private void TranslateByItself(ConversationViewModel conversation, ChatMessage message)
        {
            if (_translationAccount.IsComplete && IsTranslatedByItself(message, _settings))
            {
                _ = TranslateMessageAsync(conversation, message, isAsked: false);
            }
        }

        /// <summary>
        /// Adds the translation to a line. Without being asked it says nothing about a line that needs none, and rests for a
        /// while after a failure.
        /// </summary>
        public async Task TranslateMessageAsync(ConversationViewModel conversation, ChatMessage message, bool isAsked)
        {
            var account = _translationAccount;
            var text = TranslatableText(message, ChatLinkNames);
            if (text.Length == 0
                || (isAsked == false && (Environment.TickCount64 < _translationPausedUntil || _waitingTranslations >= MostWaitingTranslations)))
            {
                if (isAsked)
                {
                    TellAboutTranslation(conversation, "There is nothing to translate in this line.");
                }

                return;
            }

            _waitingTranslations++;
            try
            {
                if (_knownTranslations.TryGetValue(text, out var translation) == false)
                {
                    await _translationSlots.WaitAsync(_sessionLifetime.Token).ConfigureAwait(true);
                    try
                    {
                        if (isAsked == false && Environment.TickCount64 < _translationPausedUntil)
                        {
                            return;
                        }

                        translation = await (_translator ??= new ChatTranslator()).TranslateAsync(account, text, _sessionLifetime.Token).ConfigureAwait(true);
                    }
                    finally
                    {
                        _translationSlots.Release();
                    }

                    if (account != _translationAccount)
                    {
                        return;
                    }

                    if (_knownTranslations.Count >= MostKnownTranslations)
                    {
                        _knownTranslations.Clear();
                    }

                    _knownTranslations[text] = translation;
                }

                var isNeeded = translation.Text.Length > 0
                    && (translation.DetectedLanguage.Length == 0 || ChatTranslator.IsSameLanguage(translation.DetectedLanguage, account.Language) == false)
                    && string.Equals(translation.Text, text, StringComparison.CurrentCultureIgnoreCase) == false;
                DiagnosticsHub.Record("translation", "Chat line translated.", new
                {
                    service = account.Service.ToString(),
                    from = translation.DetectedLanguage,
                    to = account.Language,
                    characters = text.Length,
                    isAsked,
                    isNeeded,
                });
                if (isNeeded)
                {
                    conversation.SpokenLanguage = message.IsOwn ? conversation.SpokenLanguage : translation.DetectedLanguage;
                    if (conversation.ReplaceMessage(message, message.WithTranslation(translation.Text)))
                    {
                        AnnounceTranslation(conversation, translation.Text, isAsked);
                    }
                }
                else if (isAsked)
                {
                    TellAboutTranslation(conversation, $"This line is already in {TranslationLanguageName}.");
                }
            }
            catch (OperationCanceledException)
            {
                // Signed out meanwhile
            }
            catch (ChatTranslationException exception)
            {
                DiagnosticsHub.Record("translation", "Translation failed.", new { service = account.Service.ToString(), isAsked, error = exception.Message });
                if (isAsked)
                {
                    TellAboutTranslation(conversation, exception.Message);
                }
                else if (Environment.TickCount64 >= _translationPausedUntil)
                {
                    _translationPausedUntil = Environment.TickCount64 + (long)TranslationPause.TotalMilliseconds;
                    TellAboutTranslation(conversation, $"Chat is not translated for a minute. {exception.Message}");
                }
            }
            finally
            {
                _waitingTranslations--;
            }
        }

        private void TellAboutTranslation(ConversationViewModel conversation, string text)
        {
            var message = AddMessageTo(conversation, "System", Guid.Empty, text, ChatMessageKind.System, markUnread: false, isOwn: false);
            AnnounceSystemMessage(message);
        }

        private void AnnounceTranslation(ConversationViewModel conversation, string text, bool isAsked)
        {
            var isQuiet = _settings.AnnounceChat == false
                || (_settings.AnnounceOnlyWhenUnfocused && IsWindowActive)
                || (conversation.Kind == ConversationKind.Group && IsGroupQuiet(conversation.TargetId));
            if (isAsked || isQuiet == false)
            {
                Announcer.Announce($"Translation: {text}", AnnouncementPriority.Polite);
            }
        }
    }
}

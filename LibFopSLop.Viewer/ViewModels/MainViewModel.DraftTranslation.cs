using System.Text;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Translates what the user is writing. The result goes back into the box, and only the user sends it.</summary>
    public sealed partial class MainViewModel
    {
        private bool _isTranslatingDraft;

        /// <summary>What the chat bar over the world held before it was translated.</summary>
        public string UntranslatedWorldChat { get; private set; } = string.Empty;

        /// <summary>The languages to offer for a conversation: the one spoken there first, then the one used last.</summary>
        internal static IReadOnlyList<(string Code, string Name)> OrderDraftLanguages(string spoken, string last)
        {
            return ChatTranslator.Languages
                .OrderBy(language => spoken.Length > 0 && ChatTranslator.IsSameLanguage(language.Code, spoken) ? 0
                    : string.Equals(language.Code, last, StringComparison.Ordinal) ? 1 : 2)
                .ToArray();
        }

        /// <summary>The chat a box belongs to: the bar over the world is for nearby chat, or for one answer.</summary>
        public ConversationViewModel? DraftConversation(bool isWorldBar) => isWorldBar ? WorldChatConversation : SelectedConversation;

        public string UntranslatedDraft(bool isWorldBar) => isWorldBar ? UntranslatedWorldChat : SelectedConversation?.UntranslatedDraft ?? string.Empty;

        public async Task TranslateDraftAsync(string language, bool isWorldBar = false)
        {
            if (DraftConversation(isWorldBar) is not { } conversation || _isTranslatingDraft || _translationAccount.IsComplete == false)
            {
                return;
            }

            var original = isWorldBar ? WorldChatText : InputText;
            if (string.IsNullOrWhiteSpace(original) || DraftTranslation.IsCommand(original))
            {
                Announcer.Announce(string.IsNullOrWhiteSpace(original) ? "There is nothing to translate yet." : "Commands are not translated.", AnnouncementPriority.Polite);
                return;
            }

            _isTranslatingDraft = true;
            var account = _translationAccount with { Language = language };
            try
            {
                var result = new StringBuilder(original.Length * 2);
                var characters = 0;
                foreach (var part in DraftTranslation.Split(original, conversation.PickedMentions.Keys))
                {
                    if (part.IsKept)
                    {
                        result.Append(part.Text);
                        continue;
                    }

                    characters += part.Text.Length;
                    var translation = await (_translator ??= new ChatTranslator()).TranslateAsync(account, part.Text, _sessionLifetime.Token).ConfigureAwait(true);
                    result.Append(translation.Text.Length > 0 ? translation.Text : part.Text);
                }

                conversation.DraftLanguage = language;
                // Not over something written or another chat opened meanwhile
                var isStillThere = DraftConversation(isWorldBar) == conversation && (isWorldBar ? WorldChatText : InputText) == original;
                DiagnosticsHub.Record("translation", "Draft translated.", new { service = account.Service.ToString(), to = language, characters, isStillThere });
                if (isStillThere == false)
                {
                    return;
                }

                if (isWorldBar)
                {
                    WorldChatText = result.ToString();
                    UntranslatedWorldChat = original;
                }
                else
                {
                    InputText = result.ToString();
                    conversation.UntranslatedDraft = original;
                }

                Announcer.Announce($"Translated, not sent yet: {result}", AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException)
            {
                // Signed out meanwhile
            }
            catch (ChatTranslationException exception)
            {
                DiagnosticsHub.Record("translation", "Draft translation failed.", new { service = account.Service.ToString(), error = exception.Message });
                TellAboutTranslation(conversation, exception.Message);
            }
            finally
            {
                _isTranslatingDraft = false;
            }
        }

        public void RestoreUntranslatedDraft(bool isWorldBar)
        {
            if (isWorldBar)
            {
                WorldChatText = UntranslatedWorldChat;
                UntranslatedWorldChat = string.Empty;
            }
            else if (SelectedConversation is { UntranslatedDraft.Length: > 0 } conversation)
            {
                InputText = conversation.UntranslatedDraft;
                conversation.UntranslatedDraft = string.Empty;
            }
        }
    }
}

using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What chat actions share. Runs on the UI thread.</summary>
    public partial class DiagnosticsServer
    {
        /// <summary>
        /// Test lines are not for the people around: nearby chat is refused while anyone else is in the region, unless the
        /// request says public: true. Lines for another channel ("/42 text") are heard by objects only.
        /// </summary>
        private void RefusePublicChat(JsonElement root, string text)
        {
            var isForObjects = text.Length > 1 && text[0] == '/' && (char.IsAsciiDigit(text[1]) || (text[1] == '-' && text.Length > 2 && char.IsAsciiDigit(text[2])));
            var others = _viewModel.NearbyAvatars.Count(person => person.AgentId != _viewModel.SelfId);
            if (others > 0 && isForObjects == false && ReadFlag(root, "public") == false)
            {
                throw new HttpRequestException(409, $"{others} other people are in the region. Use conversationSend for an instant message, or pass public: true.");
            }
        }

        /// <summary>
        /// {text?} adds a made-up nearby line on this computer, {ask: true} translates the last line of the selected conversation as
        /// its menu does. Reports what is set up, never the key, and the last lines.
        /// </summary>
        private async Task<object> RunTranslationAsync(JsonElement root)
        {
            var text = ReadString(root, "text", string.Empty);
            if (text.Length > 0)
            {
                _viewModel.InjectNearbyLine(text);
            }

            var conversation = _viewModel.SelectedConversation ?? throw new InvalidOperationException("No conversation is selected.");
            if (ReadFlag(root, "ask") && conversation.Messages.LastOrDefault() is { } last)
            {
                await _viewModel.TranslateMessageAsync(conversation, last, isAsked: true);
            }

            return new
            {
                service = _viewModel.Settings.ChatTranslationService.ToString(),
                isReady = _viewModel.CanTranslateChat,
                into = _viewModel.TranslationLanguageName,
                byItself = _viewModel.Settings.TranslateChat,
                conversation = conversation.Title,
                lines = conversation.Messages.TakeLast(8).Select(static message => new { message.DisplayText, message.AccessibleText, message.Translation }).ToArray(),
            };
        }
    }
}

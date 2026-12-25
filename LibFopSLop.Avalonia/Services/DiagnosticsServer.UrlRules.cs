using System.Text.Json;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The <c>urlRules</c> and <c>chatAlerts</c> actions. Both run on the UI thread.</summary>
    public sealed partial class DiagnosticsServer
    {
        private object RunUrlRules(JsonElement root)
        {
            var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
            var use = Enum.TryParse<UrlUse>(ReadString(root, "use", nameof(UrlUse.WebLink)), ignoreCase: true, out var parsedUse) == true ? parsedUse : UrlUse.WebLink;
            if (ReadOptionalFlag(root, "browser") is { } browser)
            {
                main.SuppressBrowser = browser == false;
            }

            if (ReadOptionalFlag(root, "confirmLinks") is { } confirmLinks)
            {
                _viewModel.Settings.ConfirmWebLinks = confirmLinks;
            }

            var auto = ReadString(root, "auto", string.Empty);
            if (auto.Length > 0)
            {
                main.UrlAutoAnswer = Enum.TryParse<UrlPermissionChoice>(auto, ignoreCase: true, out var autoChoice) == true ? autoChoice : null;
            }

            var added = ReadString(root, "add", string.Empty);
            string? addedPattern = null;
            if (added.Length > 0 && UrlRules.Parse(added, ReadOptionalFlag(root, "allow") ?? false, use) is { } rule)
            {
                _viewModel.AddUrlRule(rule);
                addedPattern = rule.Pattern;
            }

            var removed = ReadString(root, "remove", string.Empty);
            if (removed.Length > 0)
            {
                _viewModel.RemoveUrlRules(_viewModel.Settings.UrlRules.Where(entry => entry.Pattern == removed).ToArray());
            }

            var answer = ReadString(root, "answer", string.Empty);
            var question = main.UrlPermission;
            var answered = false;
            if (answer.Length > 0 && question is not null && Enum.TryParse<UrlPermissionChoice>(answer, ignoreCase: true, out var choice) == true)
            {
                question.Answer(choice, ReadOptionalFlag(root, "stopAsking"));
                answered = true;
                question = null;
            }

            var requested = ReadString(root, "request", string.Empty);
            if (requested.Length > 0)
            {
                _viewModel.InjectLoadUrl(new LoadUrlRequestedEvent(
                    ReadString(root, "object", "Diagnostics object"),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    false,
                    ReadString(root, "message", string.Empty),
                    requested));
            }

            if (ReadOptionalFlag(root, "window") == true)
            {
                new UrlRulesWindow(_viewModel).Show(main);
            }

            var evaluate = ReadString(root, "evaluate", string.Empty);
            return new
            {
                verdict = LinkSafety.ParseWebAddress(evaluate) is { } address ? _viewModel.EvaluateUrl(address, use).ToString() : null,
                addedPattern,
                answered,
                question = question?.Request is { } request
                    ? new
                    {
                        heading = request.Heading,
                        reason = request.Reason,
                        message = request.Message,
                        url = request.Address.AbsoluteUri,
                        host = request.Safety.Host,
                        official = request.Safety.IsOfficial,
                        warnings = LinkSafety.Describe(request.Safety),
                        canStopAsking = request.CanStopAsking,
                        buttons = question.ButtonTexts,
                    }
                    : null,
                confirmLinks = _viewModel.Settings.ConfirmWebLinks,
                rules = _viewModel.Settings.UrlRules.Select(UrlRulesWindow.Describe).ToArray(),
            };
        }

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

        private object RunChatAlerts(JsonElement root)
        {
            var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
            var settings = _viewModel.Settings;
            settings.ChatAlertSoundEnabled = ReadOptionalFlag(root, "sound") ?? settings.ChatAlertSoundEnabled;
            settings.ChatAlertHighlight = ReadOptionalFlag(root, "highlight") ?? settings.ChatAlertHighlight;
            if (root.TryGetProperty("texts", out var texts) == true && texts.ValueKind == JsonValueKind.Array)
            {
                settings.ChatAlertTexts = texts.EnumerateArray().Select(text => text.GetString() ?? string.Empty).ToList();
            }

            _viewModel.ApplyChatAlerts();
            var sample = ReadString(root, "sample", string.Empty);
            if (sample.Length > 0)
            {
                _viewModel.InjectNearbyLine(sample);
            }

            return new
            {
                texts = settings.ChatAlertTexts,
                sound = settings.ChatAlertSoundEnabled,
                highlight = settings.ChatAlertHighlight,
                uiSoundsPlayed = _viewModel.UiSoundsPlayed,
                highlighted = main.Transcript.DescribeAlertHighlights(),
            };
        }
    }
}

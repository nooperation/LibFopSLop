using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The saved answers about supplied addresses (UF1) and the chat text alerts (TA1).</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan ChatAlertSoundSpacing = TimeSpan.FromMilliseconds(700);

        private ChatAlertMatcher? _chatAlerts;
        private long _lastChatAlertSound;

        public event EventHandler? UrlRulesChanged;

        /// <summary>Raised when the alert texts or their highlight changed, so the transcript is drawn again.</summary>
        public event EventHandler? ChatAlertsChanged;

        /// <summary>The alert texts to look for in chat.</summary>
        public ChatAlertMatcher ChatAlerts => _chatAlerts ??= new ChatAlertMatcher(_settings.ChatAlertTexts);

        public UrlVerdict EvaluateUrl(Uri address, UrlUse use) => UrlRules.Evaluate(_settings.UrlRules, address, use);

        public void AddUrlRule(UrlRule rule)
        {
            UrlRules.Add(_settings.UrlRules, rule);
            _settings.Save();
            DiagnosticsHub.Record("url-rule", "Address rule added.", new { rule.Allow, scope = rule.Scope.ToString(), rule.Pattern, use = rule.Use.ToString() });
            UrlRulesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RemoveUrlRules(IReadOnlyCollection<UrlRule> rules)
        {
            _settings.UrlRules.RemoveAll(rules.Contains);
            _settings.Save();
            DiagnosticsHub.Record("url-rule", "Address rules removed.", new { count = rules.Count });
            UrlRulesChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Tells the resident that a rule stopped something they asked for.</summary>
        public void NotifyUrlBlocked(Uri address)
        {
            var text = $"{LinkSafety.HostOf(address)} is blocked by your web address rules (Preferences, Privacy).";
            AddSystemMessage(text, ChatMessageKind.Notice);
            Announcer.Announce(text, AnnouncementPriority.Assertive);
        }

        /// <summary>Replaces the alert texts; the caller saves the settings.</summary>
        public void ApplyChatAlerts()
        {
            var alerts = new ChatAlertMatcher(_settings.ChatAlertTexts);
            _settings.ChatAlertTexts = [.. alerts.Texts];
            _chatAlerts = alerts;
            ChatAlertsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Plays the alert sound when an incoming line shows one of the alert texts. Like the other chat sounds it stays quiet
        /// during Do Not Disturb, and a burst of lines gives one sound.
        /// </summary>
        private bool CheckChatAlert(ChatMessage message)
        {
            if (ChatAlerts.IsEmpty == true || message.IsOwn == true || message.IsHistory == true
                || (message.SenderId == _selfId && _selfId != Guid.Empty)
                || ChatAlerts.FindInMessage(message.MessageText, message.Links, ChatLinkNames) is not { } found)
            {
                return false;
            }

            var quiet = _settings.ChatAlertSoundEnabled == false || IsDoNotDisturbOn();
            var now = Environment.TickCount64;
            if (quiet == false && now - _lastChatAlertSound >= ChatAlertSoundSpacing.TotalMilliseconds)
            {
                _lastChatAlertSound = now;
                PlayUiSoundEvent(_settings.ChatAlertSound, "chatAlert");
            }

            RequestAttention("alert text");
            DiagnosticsHub.Record("chat-alert", "Chat alert text found.", new { found, quiet });
            return true;
        }

        /// <summary>Diagnostics: an llLoadURL as if it had arrived.</summary>
        internal void InjectLoadUrl(LoadUrlRequestedEvent request) => HandleLoadUrl(request);

        /// <summary>Diagnostics: an incoming nearby line on this computer only. Nothing is sent.</summary>
        internal void InjectNearbyLine(string text)
        {
            AddMessageTo(_nearbyConversation, "Diagnostics", Guid.Empty, text, ChatMessageKind.Nearby, markUnread: true, isOwn: false);
        }

        /// <summary>Diagnostics: nearby chat as if it had been heard, on this computer only. Nothing is sent.</summary>
        internal void InjectNearbyChat(NearbyChatEvent chat) => HandleNearbyChat(chat);

        private bool IsDoNotDisturbOn()
        {
            try
            {
                return _session.Client?.Agent.IsDoNotDisturb == true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}

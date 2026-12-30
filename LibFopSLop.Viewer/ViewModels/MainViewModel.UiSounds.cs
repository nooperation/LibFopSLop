using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The <c>make_ui_sound</c> events this viewer has: teleport out, balance and health changes, modal alerts, new
    /// incoming conversations, starting an IM and the region restart warning. UI sounds play at forced priority through
    /// the audio engine (<c>ui_audio_callback</c>, llappviewer.cpp:497-504).
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>UISndMoneyChangeThreshold (settings.xml).</summary>
        private const int MoneyChangeSoundThreshold = 50;

        /// <summary>UISndHealthReductionThreshold (settings.xml).</summary>
        private const float HealthReductionSoundThreshold = 10f;

        private bool _uiSoundsPreloaded;
        private float _lastHealth = 100f;
        private long _uiSoundsPlayed;

        public long UiSoundsPlayed => Interlocked.Read(ref _uiSoundsPlayed);

        /// <summary><c>init_audio</c>'s preload of the UI sounds (llvieweraudio.cpp:360-398), once per session. In text only each is fetched when it is played: together they take 4 MB.</summary>
        private void PreloadUiSounds()
        {
            if (_uiSoundsPreloaded == true || IsConnected == false || IsTextOnly || _settings.MuteAudio == true)
            {
                return;
            }

            _uiSoundsPreloaded = true;
            EnsureAudioFetcher();
            foreach (var id in SoundIds.PreloadedUiSounds)
            {
                _audio.Preload(id);
            }
        }

        private void PlayUiSoundEvent(Guid soundId, string reason)
        {
            PlayUiSound(soundId);
            Interlocked.Increment(ref _uiSoundsPlayed);
            if (DiagnosticsHub.IsEnabled == true)
            {
                DiagnosticsHub.Record("audio", "UI sound.", new { soundId, reason });
            }
        }

        /// <summary><c>LLStatusBar::setBalance</c>: a move of more than 50 from a known non-zero balance.</summary>
        private void PlayBalanceChangeSound(int? previous, int balance)
        {
            if (previous is not { } old || old == 0 || Math.Abs(old - balance) <= MoneyChangeSoundThreshold)
            {
                return;
            }

            PlayUiSoundEvent(old > balance ? SoundIds.UiMoneyChangeDown : SoundIds.UiMoneyChangeUp, "balance");
        }

        /// <summary><c>LLStatusBar::setHealth</c>: a drop of more than 10 plays the female or male hurt sound.</summary>
        private void HandleSimHealth(SimHealthEvent health)
        {
            var previous = _lastHealth;
            _lastHealth = health.Health;
            SetParcelIconHealth(health.Health);
            if (previous - health.Health > HealthReductionSoundThreshold)
            {
                PlayUiSoundEvent(IsAvatarFemaleForMotions(SelfId) ? SoundIds.UiHealthReductionFemale : SoundIds.UiHealthReductionMale, "health");
            }
        }

        /// <summary>
        /// <c>LLIMMgr::addMessage</c>'s new-conversation sound (llimview.cpp:3385-3392): PlaySoundNewConversation, not
        /// while Do Not Disturb is on.
        /// </summary>
        private void PlayNewConversationSound(bool isNew, string text)
        {
            if (isNew == false || _settings.PlaySoundNewConversation == false)
            {
                return;
            }

            // A mention plays its own sound instead when PlaySoundChatMention is on (llimview.cpp:3387-3391).
            if (_settings.PlaySoundChatMention == true && SlUrlMatcher.ContainsAgentMention(text, SelfId) == true)
            {
                return;
            }

            try
            {
                if (_session.Client?.Agent.IsDoNotDisturb == true)
                {
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                return;
            }

            _lastMessageSound = Environment.TickCount64;
            PlayUiSoundEvent(SoundIds.UiNewIncomingImSession, "newConversation");
        }

        /// <summary>A burst of lines makes one sound a second, and a new conversation is not heard twice.</summary>
        private const long MessageSoundSpacing = 1000;

        private long _lastMessageSound;

        /// <summary>The PlaySound* setting of one kind of message, offer or call. Quiet while Do Not Disturb is on.</summary>
        private void PlayMessageSound(MessageSounds kind)
        {
            if (kind == MessageSounds.None || (_settings.MessageSounds & kind) == 0 || IsDoNotDisturbOn())
            {
                return;
            }

            var now = Environment.TickCount64;
            if (now - _lastMessageSound < MessageSoundSpacing)
            {
                return;
            }

            _lastMessageSound = now;
            PlayUiSoundEvent(kind == MessageSounds.VoiceCall ? SoundIds.UiStartIm : SoundIds.UiNewIncomingImSession, kind.ToString());
        }

        /// <summary>
        /// <c>on_new_message</c>'s mention sound (llimview.cpp:202-286): PlaySoundChatMention, a mention of you, not
        /// from an object and not while Do Not Disturb is on.
        /// </summary>
        private void PlayChatMentionSound(ChatSenderKind senderKind)
        {
            if (_settings.PlaySoundChatMention == false || senderKind == ChatSenderKind.Object)
            {
                return;
            }

            try
            {
                if (_session.Client?.Agent.IsDoNotDisturb == true)
                {
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                return;
            }

            PlayUiSoundEvent(SoundIds.UiChatMention, "chatMention");
        }

        private bool HasConversation(ConversationKind kind, Guid targetId)
        {
            foreach (var conversation in Conversations)
            {
                if (conversation.Kind == kind && conversation.TargetId == targetId)
                {
                    return true;
                }
            }

            return false;
        }

        private void ResetUiSoundState()
        {
            _uiSoundsPreloaded = false;
            _lastHealth = 100f;
        }
    }
}

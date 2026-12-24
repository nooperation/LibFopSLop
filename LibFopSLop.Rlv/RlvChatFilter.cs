using System;
using System.Collections.Generic;
using System.Linq;

namespace LibFopSLop.Rlv
{
    public enum RlvChatVolume
    {
        Whisper,
        Normal,
        Shout,
    }

    /// <summary>What to do with a line of nearby chat the user typed, after the current restrictions were applied.</summary>
    public sealed class RlvOutgoingChat
    {
        internal RlvOutgoingChat(bool send, string text, RlvChatVolume volume, IReadOnlyList<int> redirectChannels, string redirectText)
        {
            Send = send;
            Text = text;
            Volume = volume;
            RedirectChannels = redirectChannels;
            RedirectText = redirectText;
        }

        /// <summary>False when nothing is to be said on the channel the user chose.</summary>
        public bool Send { get; }

        /// <summary>The text to say; a restricted line can come back shortened or as "...".</summary>
        public string Text { get; }

        public RlvChatVolume Volume { get; }

        /// <summary>Channels the original text goes to instead (<c>@redirchat</c>, <c>@rediremote</c>).</summary>
        public IReadOnlyList<int> RedirectChannels { get; }

        public string RedirectText { get; }
    }

    /// <summary>
    /// The chat rules of the RestrainedLove API as the widely used viewer implementation applies them: volume
    /// clamping, redirection, the <c>@sendchat</c> filter with its emote, slash-command and ((OOC)) allowances, the
    /// channel restrictions, and what a restricted listener sees of chat they may not receive.
    /// </summary>
    public sealed class RlvChatFilter
    {
        public const int DebugChannel = int.MaxValue;
        public const string Ellipsis = "...";
        public const string EmoteEllipsis = "/me ...";
        private const int TruncatedEmoteLength = 20;
        private const int LongestOpenSlashCommand = 7;
        private static readonly char[] _forbiddenEmoteCharacters = ['"', '(', ')', '*', '=', '^', '_', '?', '~'];

        private readonly RlvPermissionsService _permissions;
        private readonly RlvSettings _settings;

        internal RlvChatFilter(RlvPermissionsService permissions, RlvSettings settings)
        {
            _permissions = permissions;
            _settings = settings;
        }

        /// <summary>An emote starts with <c>/me</c> followed by a space or an apostrophe and has text after it.</summary>
        public static bool IsEmote(string text)
        {
            return text != null && text.Length > 4
                && (text.StartsWith("/me ", StringComparison.Ordinal) || text.StartsWith("/me'", StringComparison.Ordinal));
        }

        /// <summary>
        /// Applies the restrictions to a line of nearby chat before it is sent. Channel 0 is public chat; any other
        /// channel is a script channel.
        /// </summary>
        public RlvOutgoingChat FilterOutgoing(string text, RlvChatVolume volume, int channel)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            if (channel != 0)
            {
                var allowed = _permissions.CanChat(channel, text);
                if (allowed && channel == DebugChannel)
                {
                    // The debug channel shows as public chat in viewers, so it follows the public chat restrictions
                    var emoteOnDebug = IsEmote(text);
                    allowed = _permissions.CanSendChat()
                        && (emoteOnDebug ? !_permissions.TryGetRedirEmoteChannels(out _) : !_permissions.TryGetRedirChatChannels(out _));
                }

                return new RlvOutgoingChat(allowed, text, volume, Array.Empty<int>(), string.Empty);
            }

            volume = ClampVolume(volume);
            var emote = IsEmote(text);
            var redirected = emote
                ? _permissions.TryGetRedirEmoteChannels(out var channels)
                : _permissions.TryGetRedirChatChannels(out channels);

            // Chat that @sendchat would let through unchanged (a short slash command, ((OOC)) text) is not redirected
            if (redirected && text.Length != 0 && (emote || FilterRestrictedChat(text, false, out _)))
            {
                var open = channels.Where(target => target != 0 && _permissions.CanChat(target, text)).ToList();
                return new RlvOutgoingChat(false, text, volume, open, text);
            }

            if (!_permissions.CanSendChat())
            {
                FilterRestrictedChat(text, true, out text);
            }

            return new RlvOutgoingChat(text.Length != 0, text, volume, Array.Empty<int>(), string.Empty);
        }

        /// <summary>
        /// What the user sees of a line of nearby chat from <paramref name="senderId"/>: the line itself, or "..."
        /// (for an emote "/me ...") when they may not receive it; empty, meaning show nothing, when
        /// <see cref="RlvSettings.ShowEllipsis"/> is off.
        /// </summary>
        public string FilterIncoming(string text, Guid senderId)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }

            if (_permissions.CanReceiveChat(text, senderId))
            {
                return text;
            }

            if (IsEmote(text))
            {
                return _settings.ShowEllipsis ? EmoteEllipsis : string.Empty;
            }

            FilterRestrictedChat(text, false, out var shown);
            return shown;
        }

        /// <summary>
        /// The volume a restricted user's chat goes out at: <c>@chatnormal</c> turns normal chat and shouts into
        /// whispers, <c>@chatshout</c> turns shouts into normal chat, <c>@chatwhisper</c> turns whispers into normal chat.
        /// </summary>
        public RlvChatVolume ClampVolume(RlvChatVolume volume)
        {
            if ((volume == RlvChatVolume.Shout || volume == RlvChatVolume.Normal) && !_permissions.CanChatNormal())
            {
                return RlvChatVolume.Whisper;
            }

            if (volume == RlvChatVolume.Shout && !_permissions.CanChatShout())
            {
                return RlvChatVolume.Normal;
            }

            if (volume == RlvChatVolume.Whisper && !_permissions.CanChatWhisper())
            {
                return RlvChatVolume.Normal;
            }

            return volume;
        }

        /// <summary>
        /// The <c>@sendchat</c> filter. Returns true when the text was replaced by "...". An emote is cut to
        /// twenty characters (or to its first full stop) unless <c>@emote=add</c> lifted that.
        /// </summary>
        private bool FilterRestrictedChat(string text, bool filterEmote, out string filtered)
        {
            filtered = text;
            if (text.Length == 0)
            {
                return false;
            }

            var replace = false;
            if (IsEmote(text))
            {
                if (filterEmote)
                {
                    if (text.IndexOfAny(_forbiddenEmoteCharacters) != -1
                        || text.Contains(" -") || text.Contains("- ") || text.Contains("''"))
                    {
                        replace = true;
                    }
                    else if (_permissions.CanEmote())
                    {
                        // No @emote=add exception is in place, so the emote is shortened
                        var stop = text.IndexOf('.');
                        var length = stop > 0 && stop < TruncatedEmoteLength ? stop + 1 : TruncatedEmoteLength;
                        filtered = TruncateCharacters(text, length);
                    }
                }
            }
            else if (text[0] == '/')
            {
                replace = CountCharacters(text) > LongestOpenSlashCommand;
            }
            else if (!_settings.CanOoc || text.Length < 4 || !text.StartsWith("((", StringComparison.Ordinal) || !text.EndsWith("))", StringComparison.Ordinal))
            {
                replace = true;
            }

            // Without the ellipsis setting the line is dropped (rlvhandler.cpp:1295)
            if (replace)
            {
                filtered = _settings.ShowEllipsis ? Ellipsis : string.Empty;
            }

            return replace;
        }

        private static int CountCharacters(string text)
        {
            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (!char.IsLowSurrogate(text[i]))
                {
                    count++;
                }
            }

            return count;
        }

        private static string TruncateCharacters(string text, int characters)
        {
            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsLowSurrogate(text[i]))
                {
                    continue;
                }

                if (count == characters)
                {
                    return text.Substring(0, i);
                }

                count++;
            }

            return text;
        }
    }
}

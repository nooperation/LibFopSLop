using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Models
{
    public enum ChatMessageKind
    {
        Nearby,
        Whisper,
        Shout,
        Direct,
        Group,
        Conference,
        System,
        Server,
        Notice,
        Error,

        /// <summary>A local region-presence line such as "Add player: Name entered the region".</summary>
        Presence,
    }

    public enum ChatSenderKind
    {
        Agent,
        Object,
        System,
    }

    /// <summary>One immutable transcript row with precomputed visual and spoken representations.</summary>
    public sealed class ChatMessage
    {
        private ChatMessage(
            DateTimeOffset timestamp,
            Guid senderId,
            Guid ownerId,
            ChatSenderKind senderKind,
            string senderName,
            string senderLabel,
            string text,
            ChatMessageKind kind,
            bool isOwn,
            bool isHistory,
            string? contextName,
            string timestampText,
            string contextPrefix,
            string senderSuffix,
            string displayText,
            string accessibleText,
            string copyText)
        {
            Timestamp = timestamp;
            SenderId = senderId;
            OwnerId = ownerId;
            SenderKind = senderKind;
            SenderName = senderName;
            SenderLabel = senderLabel;
            Text = text;
            Kind = kind;
            IsOwn = isOwn;
            IsHistory = isHistory;
            ContextName = contextName;
            TimestampText = timestampText;
            ContextPrefix = contextPrefix;
            SenderSuffix = senderSuffix;
            DisplayText = displayText;
            AccessibleText = accessibleText;
            CopyText = copyText;
        }

        public DateTimeOffset Timestamp { get; }
        public Guid SenderId { get; }

        /// <summary>Owner of a scripted object; empty for agents and system messages.</summary>
        public Guid OwnerId { get; }
        public ChatSenderKind SenderKind { get; }
        public string SenderName { get; }
        public string SenderLabel { get; }
        public string Text { get; }
        public ChatMessageKind Kind { get; }
        public bool IsOwn { get; }

        /// <summary>True for messages loaded from persisted or session history rather than received live.</summary>
        public bool IsHistory { get; }

        /// <summary>Whether an object said it. A line read from a chat log has only its text, where the viewer wrote "Name (object): …".</summary>
        public bool IsFromObject => SenderKind == ChatSenderKind.Object || (IsHistory && SenderLabel.Length == 0 && IsLoggedFromObject(DisplayText));

        private static bool IsLoggedFromObject(string line)
        {
            var mark = line.IndexOf(" (object", StringComparison.Ordinal);
            if (mark < 0 || (line.AsSpan(mark).StartsWith(" (object)") == false && line.AsSpan(mark).StartsWith(" (object alert)") == false))
            {
                return false;
            }

            // After the first colon it is what somebody said; the time in front has colons without a space
            return line.AsSpan(0, mark).Contains(": ", StringComparison.Ordinal) == false;
        }
        public string? ContextName { get; }

        /// <summary>The timestamp fragment shown before the sender, or empty when timestamps are off.</summary>
        public string TimestampText { get; }

        /// <summary>The group or conference label shown before the sender.</summary>
        public string ContextPrefix { get; }

        /// <summary>The verb and punctuation after the sender label, for example " whispers:".</summary>
        public string SenderSuffix { get; }

        /// <summary>"/me waves": shown as "Alex waves", leaning.</summary>
        public bool IsEmote => IsEmoteLine(Kind, SenderKind, Text);

        /// <summary>The message body without sender metadata; selectable in the transcript. That of an emote starts right after the name.</summary>
        public string MessageText => IsEmote ? Emote.Body(Text) : Text;

        private IReadOnlyList<SlUrlMatch>? _links;

        /// <summary>
        /// The links in the message body, found on first use the way chat history finds them (untrusted text,
        /// llchathistory.cpp:1190; <see cref="SlUrlMatcher"/>), and the times in Second Life time.
        /// </summary>
        public IReadOnlyList<SlUrlMatch> Links => _links ??= GridTimes.AddTo(SlUrlMatcher.FindAll(MessageText), MessageText, Timestamp);

        /// <summary>The resident whose profile should open for this row, or empty for system messages.</summary>
        public Guid ProfileAgentId => SenderKind == ChatSenderKind.Object ? OwnerId : SenderId;

        public bool IsSenderInteractive => ProfileAgentId != Guid.Empty
            && SenderKind is ChatSenderKind.Agent or ChatSenderKind.Object;

        public string SenderActionName => SenderKind == ChatSenderKind.Object
            ? $"Open owner's profile for {SenderLabel}"
            : $"Open profile of {SenderLabel}";

        /// <summary>The single line shown in the transcript.</summary>
        public string DisplayText { get; }

        /// <summary>What a translation service made of the message, or empty.</summary>
        public string Translation { get; private init; } = string.Empty;

        /// <summary>The same row with a translation, in brackets after the text (translateSuccess, llviewermessage.cpp:2326).</summary>
        public ChatMessage WithTranslation(string translation)
        {
            var suffix = $" ({translation})";
            return new ChatMessage(
                Timestamp,
                SenderId,
                OwnerId,
                SenderKind,
                SenderName,
                SenderLabel,
                Text,
                Kind,
                IsOwn,
                IsHistory,
                ContextName,
                TimestampText,
                ContextPrefix,
                SenderSuffix,
                Plain(DisplayText, RepeatsText) + suffix + RepeatsText,
                Plain(AccessibleText, SpokenRepeats(Repeats)) + $". Translation: {translation}" + SpokenRepeats(Repeats),
                Plain(CopyText, RepeatsText) + suffix + RepeatsText)
            {
                Translation = translation,
                Repeats = Repeats,
            };

            // Each of these ends with the message, an earlier translation and the count
            string Plain(string text, string count)
            {
                text = text[..^count.Length];
                return Translation.Length == 0 ? text : text[..(text.LastIndexOf(MessageText, StringComparison.Ordinal) + MessageText.Length)];
            }
        }

        /// <summary>Second Life did not confirm this own line; it can be sent again.</summary>
        public bool IsUndelivered { get; private init; }

        public const string UndeliveredText = "This may not have arrived.";

        /// <summary>The same row with the note that it may not have arrived. What is copied or saved stays as it was.</summary>
        public ChatMessage AsUndelivered()
        {
            return new ChatMessage(
                Timestamp,
                SenderId,
                OwnerId,
                SenderKind,
                SenderName,
                SenderLabel,
                Text,
                Kind,
                IsOwn,
                IsHistory,
                ContextName,
                TimestampText,
                ContextPrefix,
                SenderSuffix,
                DisplayText,
                $"{AccessibleText}. {UndeliveredText}",
                CopyText)
            {
                Translation = Translation,
                Repeats = Repeats,
                IsUndelivered = true,
            };
        }

        /// <summary>How often an object said this in a row; the line stands for all of them.</summary>
        public int Repeats { get; private init; } = 1;

        /// <summary>What the transcript shows after a line that stands for several, or nothing.</summary>
        public string RepeatsText => RepeatsTextOf(Repeats);

        private static string RepeatsTextOf(int repeats) => repeats > 1 ? $" (×{repeats})" : string.Empty;

        private static string SpokenRepeats(int repeats) => repeats > 1 ? $" Said {repeats} times." : string.Empty;

        /// <summary>
        /// This line of an object as one with <paramref name="earlier"/>, when that is the same said by the same object on the same day, else null.
        /// A whole sentence also counts when another object of the same owner says it: a crowd of objects, often named after those who are near.
        /// The time is that of the last. Lines of residents are never put together: what a person says twice they say twice.
        /// </summary>
        /// <param name="selfId">Of one's own objects each keeps its lines: which of them spoke matters to who writes their scripts.</param>
        public ChatMessage? TryJoin(ChatMessage earlier, Guid selfId = default)
        {
            const int Sentence = 24;
            var isSameSpeaker = earlier.SenderId == SenderId && string.Equals(earlier.SenderName, SenderName, StringComparison.Ordinal);
            var isSameOwner = OwnerId != Guid.Empty && OwnerId != selfId && earlier.OwnerId == OwnerId && Text.Length >= Sentence;
            if (SenderKind != ChatSenderKind.Object
                || earlier.SenderKind != SenderKind
                || earlier.Kind != Kind
                || (isSameSpeaker == false && isSameOwner == false)
                || earlier.IsHistory != IsHistory
                || earlier.Translation.Length > 0
                || earlier.Timestamp.ToLocalTime().Date != Timestamp.ToLocalTime().Date
                || string.Equals(earlier.Text, Text, StringComparison.Ordinal) == false)
            {
                return null;
            }

            var repeats = earlier.Repeats + 1;
            var suffix = RepeatsTextOf(repeats);
            return new ChatMessage(
                Timestamp,
                SenderId,
                OwnerId,
                SenderKind,
                SenderName,
                SenderLabel,
                Text,
                Kind,
                IsOwn,
                IsHistory,
                ContextName,
                TimestampText,
                ContextPrefix,
                SenderSuffix,
                DisplayText + suffix,
                AccessibleText + SpokenRepeats(repeats),
                CopyText + suffix)
            {
                Repeats = repeats,
            };
        }

        /// <summary>A spoken form that avoids punctuation-only cues and names the message kind.</summary>
        public string AccessibleText { get; }

        /// <summary>The same with the names of people, groups and places instead of their addresses, which are mostly an id.</summary>
        public string AccessibleTextWith(ISlUrlNameSource? names)
        {
            return Links.Count == 0 || MessageText.Length == 0
                ? AccessibleText
                : AccessibleText.Replace(MessageText, MessageParts.Text(MessageText, Links, names), StringComparison.Ordinal);
        }

        /// <summary>The same for the voice, without the time: it is read as it comes in.</summary>
        public string TextToHear(ViewerSettings settings, ISlUrlNameSource? names = null)
        {
            var time = $"At {FormatSpokenTime(Timestamp, settings)}, ";
            var text = AccessibleTextWith(names);
            return text.StartsWith(time, StringComparison.Ordinal) ? text[time.Length..] : text;
        }

        /// <summary>Plain text used by copy-transcript.</summary>
        public string CopyText { get; }

        public static ChatMessage Create(
            DateTimeOffset timestamp,
            Guid senderId,
            string senderName,
            string text,
            ChatMessageKind kind,
            bool isOwn,
            ViewerSettings settings,
            string? contextName = null,
            ChatSenderKind senderKind = ChatSenderKind.Agent,
            Guid ownerId = default,
            bool isHistory = false,
            bool isModerator = false)
        {
            var cleanText = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            if (senderKind == ChatSenderKind.Agent
                && kind is ChatMessageKind.System or ChatMessageKind.Notice or ChatMessageKind.Error or ChatMessageKind.Server
                && senderId == Guid.Empty)
            {
                senderKind = ChatSenderKind.System;
            }

            var cleanName = (senderName ?? string.Empty).Trim();
            var displaySender = string.IsNullOrWhiteSpace(cleanName)
                ? senderKind == ChatSenderKind.Object ? "Unnamed object" : "System"
                : cleanName;
            var senderLabel = kind switch
            {
                ChatMessageKind.System => "System",
                ChatMessageKind.Server => displaySender,
                ChatMessageKind.Error when senderKind == ChatSenderKind.Object => displaySender,
                ChatMessageKind.Error => "Error",
                ChatMessageKind.Notice when senderKind == ChatSenderKind.System => "Notice",
                _ => displaySender,
            };
            var isEmote = IsEmoteLine(kind, senderKind, cleanText);
            var senderSuffix = isEmote ? senderKind == ChatSenderKind.Object ? " (object)" : string.Empty : BuildSenderSuffix(kind, senderKind);
            var contextPrefix = BuildContextPrefix(kind, contextName);
            var timestampText = settings.ShowTimestamps ? $"[{FormatTimestamp(timestamp, settings)}] " : "";
            var messagePrefix = $"{timestampText}{contextPrefix}{senderLabel}{senderSuffix}";
            var display = isEmote ? $"{messagePrefix}{Emote.Body(cleanText)}" : $"{messagePrefix} {cleanText}";
            var spokenSender = isModerator ? $"moderator {senderLabel}" : senderLabel;
            var spoken = isEmote
                ? $"{SpokenEmotePrefix(kind, senderKind, contextName)}{spokenSender}{Emote.Body(cleanText)}"
                : $"{SpokenPrefix(kind, spokenSender, senderKind, contextName)}{cleanText}";
            var accessible = settings.ShowTimestamps ? $"At {FormatSpokenTime(timestamp, settings)}, {spoken}" : spoken;
            if (isHistory == true)
            {
                accessible = "Historic message. " + accessible;
            }

            return new ChatMessage(
                timestamp,
                senderId,
                ownerId,
                senderKind,
                displaySender,
                senderLabel,
                cleanText,
                kind,
                isOwn,
                isHistory,
                contextName,
                timestampText,
                contextPrefix,
                // Only on screen: the log and copied lines keep the plain name
                isModerator && isEmote == false ? $" (moderator){senderSuffix}" : senderSuffix,
                display,
                accessible,
                display);
        }

        /// <summary>
        /// A transcript line read back from a local chat log (CL1): the text exactly as it was displayed when logged,
        /// with no sender link, drawn in the history colour like the official greyed history block.
        /// </summary>
        public static ChatMessage CreateLogged(DateTimeOffset timestamp, string loggedText)
        {
            var text = (loggedText ?? string.Empty).TrimEnd();
            return new ChatMessage(
                timestamp,
                Guid.Empty,
                Guid.Empty,
                ChatSenderKind.System,
                string.Empty,
                string.Empty,
                text,
                ChatMessageKind.Nearby,
                false,
                true,
                null,
                string.Empty,
                string.Empty,
                string.Empty,
                text,
                "Historic message. " + text,
                text);
        }

        private static string BuildContextPrefix(ChatMessageKind kind, string? contextName)
        {
            return kind switch
            {
                ChatMessageKind.Group => $"[{Fallback(contextName, "Group")}] ",
                ChatMessageKind.Conference => $"[{Fallback(contextName, "Conference")}] ",
                ChatMessageKind.Presence => $"{Fallback(contextName, "Update")}: ",
                _ => string.Empty,
            };
        }

        /// <summary>
        /// Lines of residents and objects (<c>llviewermessage.cpp:2469</c>, <c>llimprocessing.cpp:1077</c>), not the notices, alerts
        /// and reports with a word of their own before the text.
        /// </summary>
        private static bool IsEmoteLine(ChatMessageKind kind, ChatSenderKind senderKind, string text)
        {
            return senderKind != ChatSenderKind.System
                && Emote.Is(text)
                && (kind is ChatMessageKind.Nearby
                    or ChatMessageKind.Whisper
                    or ChatMessageKind.Shout
                    or ChatMessageKind.Direct
                    or ChatMessageKind.Group
                    or ChatMessageKind.Conference
                    // The instant message of an object
                    || (kind == ChatMessageKind.Notice && senderKind == ChatSenderKind.Object));
        }

        private static string SpokenEmotePrefix(ChatMessageKind kind, ChatSenderKind senderKind, string? contextName)
        {
            return kind switch
            {
                ChatMessageKind.Direct => "instant message: ",
                ChatMessageKind.Group => $"in group {Fallback(contextName, "Group")}: ",
                ChatMessageKind.Conference => $"in conference {Fallback(contextName, "Conference")}: ",
                _ => senderKind == ChatSenderKind.Object ? "object " : string.Empty,
            };
        }

        private static string BuildSenderSuffix(ChatMessageKind kind, ChatSenderKind senderKind)
        {
            if (senderKind == ChatSenderKind.Object)
            {
                return kind switch
                {
                    ChatMessageKind.Error => " (object alert):",
                    ChatMessageKind.Whisper => " (object) whispers:",
                    ChatMessageKind.Shout => " (object) shouts:",
                    _ => " (object):",
                };
            }

            return kind switch
            {
                ChatMessageKind.System => ":",
                ChatMessageKind.Error => ":",
                ChatMessageKind.Notice => senderKind == ChatSenderKind.System ? ":" : " sent a notice:",
                ChatMessageKind.Presence => string.Empty,
                ChatMessageKind.Whisper => " whispers:",
                ChatMessageKind.Shout => " shouts:",
                _ => ":",
            };
        }

        private static string SpokenPrefix(
            ChatMessageKind kind,
            string senderLabel,
            ChatSenderKind senderKind,
            string? contextName)
        {
            if (senderKind == ChatSenderKind.Object)
            {
                return kind switch
                {
                    ChatMessageKind.Notice => $"object {senderLabel} sent a notice: ",
                    ChatMessageKind.Error => $"object {senderLabel} sent an alert: ",
                    ChatMessageKind.Whisper => $"object {senderLabel} whispered: ",
                    ChatMessageKind.Shout => $"object {senderLabel} shouted: ",
                    _ => $"object {senderLabel} said: ",
                };
            }

            return kind switch
            {
                ChatMessageKind.System => "system message: ",
                ChatMessageKind.Server => $"{senderLabel} server message: ",
                ChatMessageKind.Error => "error: ",
                ChatMessageKind.Notice => senderKind == ChatSenderKind.System
                    ? "notice: "
                    : $"{senderLabel} sent a notice: ",
                ChatMessageKind.Presence => $"{Fallback(contextName, "Update")}: {senderLabel} ",
                ChatMessageKind.Whisper => $"{senderLabel} whispered: ",
                ChatMessageKind.Shout => $"{senderLabel} shouted: ",
                ChatMessageKind.Direct => $"{senderLabel} sent an instant message: ",
                ChatMessageKind.Group => $"{senderLabel} said in group {Fallback(contextName, "Group")}: ",
                ChatMessageKind.Conference => $"{senderLabel} said in conference {Fallback(contextName, "Conference")}: ",
                _ => $"{senderLabel} said: ",
            };
        }

        private static string Fallback(string? value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        public static string FormatTimestamp(DateTimeOffset timestamp, ViewerSettings settings)
        {
            var local = timestamp.ToLocalTime();
            string format;
            if (settings.Use24HourClock == true)
            {
                format = settings.ShowSeconds == true ? "HH:mm:ss" : "HH:mm";
            }
            else
            {
                format = settings.ShowSeconds == true ? "h:mm:ss tt" : "h:mm tt";
            }

            return local.ToString(format, CultureInfo.CurrentCulture);
        }

        public static string FormatSpokenTime(DateTimeOffset timestamp, ViewerSettings settings)
        {
            var local = timestamp.ToLocalTime();
            string format;
            if (settings.Use24HourClock == true)
            {
                format = settings.ShowSeconds == true ? "HH:mm:ss" : "HH:mm";
            }
            else
            {
                format = "h:mm tt";
            }

            return local.ToString(format, CultureInfo.CurrentCulture);
        }

    }
}

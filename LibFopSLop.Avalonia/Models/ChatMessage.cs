using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Services;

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
        Notice,
        Error,
    }

    /// <summary>One immutable transcript row with precomputed visual and spoken representations.</summary>
    public sealed class ChatMessage
    {
        private ChatMessage(
            DateTimeOffset timestamp,
            Guid senderId,
            string senderName,
            string text,
            ChatMessageKind kind,
            bool isOwn,
            string? contextName,
            string displayText,
            string accessibleText,
            string copyText)
        {
            Timestamp = timestamp;
            SenderId = senderId;
            SenderName = senderName;
            Text = text;
            Kind = kind;
            IsOwn = isOwn;
            ContextName = contextName;
            DisplayText = displayText;
            AccessibleText = accessibleText;
            CopyText = copyText;
        }

        public DateTimeOffset Timestamp { get; }
        public Guid SenderId { get; }
        public string SenderName { get; }
        public string Text { get; }
        public ChatMessageKind Kind { get; }
        public bool IsOwn { get; }
        public string? ContextName { get; }

        /// <summary>The single line shown in the transcript.</summary>
        public string DisplayText { get; }

        /// <summary>A spoken form that avoids punctuation-only cues and names the message kind.</summary>
        public string AccessibleText { get; }

        /// <summary>Plain text used by copy-transcript.</summary>
        public string CopyText { get; }

        private static readonly IBrush NearbyAccent = new ImmutableSolidColorBrush(Color.Parse("#3D7DD8"));
        private static readonly IBrush WhisperAccent = new ImmutableSolidColorBrush(Color.Parse("#8E6BC8"));
        private static readonly IBrush ShoutAccent = new ImmutableSolidColorBrush(Color.Parse("#D47A1F"));
        private static readonly IBrush DirectAccent = new ImmutableSolidColorBrush(Color.Parse("#25935F"));
        private static readonly IBrush GroupAccent = new ImmutableSolidColorBrush(Color.Parse("#B64E86"));
        private static readonly IBrush ConferenceAccent = new ImmutableSolidColorBrush(Color.Parse("#2B8F98"));
        private static readonly IBrush SystemAccent = new ImmutableSolidColorBrush(Color.Parse("#6B7280"));
        private static readonly IBrush NoticeAccent = new ImmutableSolidColorBrush(Color.Parse("#A07800"));
        private static readonly IBrush ErrorAccent = new ImmutableSolidColorBrush(Color.Parse("#B83A2E"));
        private static readonly IBrush OwnBackground = new ImmutableSolidColorBrush(Color.Parse("#140F6CBD"));
        private static readonly IBrush SystemBackground = new ImmutableSolidColorBrush(Color.Parse("#12FFC107"));
        private static readonly IBrush ErrorBackground = new ImmutableSolidColorBrush(Color.Parse("#18C0392B"));

        /// <summary>A narrow colour cue for the transcript; the kind is always spelled out in the text.</summary>
        public IBrush AccentBrush => Kind switch
        {
            ChatMessageKind.Whisper => WhisperAccent,
            ChatMessageKind.Shout => ShoutAccent,
            ChatMessageKind.Direct => DirectAccent,
            ChatMessageKind.Group => GroupAccent,
            ChatMessageKind.Conference => ConferenceAccent,
            ChatMessageKind.System => SystemAccent,
            ChatMessageKind.Notice => NoticeAccent,
            ChatMessageKind.Error => ErrorAccent,
            _ => NearbyAccent,
        };

        /// <summary>A subtle message tint that follows the theme because it uses alpha.</summary>
        public IBrush MessageBackground
        {
            get
            {
                if (Kind == ChatMessageKind.Error)
                {
                    return ErrorBackground;
                }

                if (Kind is ChatMessageKind.System or ChatMessageKind.Notice)
                {
                    return SystemBackground;
                }

                return IsOwn == true ? OwnBackground : Brushes.Transparent;
            }
        }

        public static ChatMessage Create(
            DateTimeOffset timestamp,
            Guid senderId,
            string senderName,
            string text,
            ChatMessageKind kind,
            bool isOwn,
            ViewerSettings settings,
            string? contextName = null)
        {
            var cleanText = (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            var displaySender = isOwn ? "You" : string.IsNullOrWhiteSpace(senderName) ? "Unknown" : senderName;
            var time = FormatTimestamp(timestamp, settings);

            var (visualPrefix, spokenPrefix) = Prefixes(kind, displaySender, isOwn, contextName);
            var display = settings.ShowTimestamps
                ? $"[{time}] {visualPrefix}{cleanText}"
                : $"{visualPrefix}{cleanText}";
            var accessible = settings.ShowTimestamps
                ? $"At {FormatSpokenTime(timestamp, settings)}, {spokenPrefix}{cleanText}"
                : $"{spokenPrefix}{cleanText}";
            var copy = settings.ShowTimestamps ? $"[{time}] {visualPrefix}{cleanText}" : $"{visualPrefix}{cleanText}";

            return new ChatMessage(
                timestamp,
                senderId,
                displaySender,
                cleanText,
                kind,
                isOwn,
                contextName,
                display,
                accessible,
                copy);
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

        private static (string Visual, string Spoken) Prefixes(
            ChatMessageKind kind,
            string displaySender,
            bool isOwn,
            string? contextName)
        {
            return kind switch
            {
                ChatMessageKind.Whisper => (isOwn ? "You whisper: " : $"{displaySender} whispers: ", isOwn ? "you whispered: " : $"{displaySender} whispered: "),
                ChatMessageKind.Shout => (isOwn ? "You shout: " : $"{displaySender} shouts: ", isOwn ? "you shouted: " : $"{displaySender} shouted: "),
                ChatMessageKind.Direct => (isOwn ? "You: " : $"IM from {displaySender}: ", isOwn ? "you sent an instant message: " : $"instant message from {displaySender}: "),
                ChatMessageKind.Group => ($"[{contextName ?? "Group"}] {displaySender}: ", isOwn ? $"you said in group {contextName}: " : $"{displaySender} said in group {contextName}: "),
                ChatMessageKind.Conference => ($"[Conference] {displaySender}: ", isOwn ? "you said in the conference: " : $"{displaySender} said in the conference: "),
                ChatMessageKind.System => ("System: ", "system message: "),
                ChatMessageKind.Notice => ("Notice: ", "notice: "),
                ChatMessageKind.Error => ("Error: ", "error: "),
                _ => ($"{displaySender}: ", isOwn ? "you said: " : $"{displaySender} said: "),
            };
        }
    }
}

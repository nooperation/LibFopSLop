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
        public string? ContextName { get; }

        /// <summary>The timestamp fragment shown before the sender, or empty when timestamps are off.</summary>
        public string TimestampText { get; }

        /// <summary>The group or conference label shown before the sender.</summary>
        public string ContextPrefix { get; }

        /// <summary>The verb and punctuation after the sender label, for example " whispers:".</summary>
        public string SenderSuffix { get; }

        /// <summary>The message body without sender metadata; selectable in the transcript.</summary>
        public string MessageText => Text;

        private IReadOnlyList<SlUrlMatch>? _links;

        /// <summary>
        /// The links in the message body, found on first use the way chat history finds them (untrusted text,
        /// llchathistory.cpp:1190; <see cref="SlUrlMatcher"/>).
        /// </summary>
        public IReadOnlyList<SlUrlMatch> Links => _links ??= SlUrlMatcher.FindAll(Text);

        /// <summary>The resident whose profile should open for this row, or empty for system messages.</summary>
        public Guid ProfileAgentId => SenderKind == ChatSenderKind.Object ? OwnerId : SenderId;

        public bool IsSenderInteractive => ProfileAgentId != Guid.Empty
            && SenderKind is ChatSenderKind.Agent or ChatSenderKind.Object;

        public string SenderActionName => SenderKind == ChatSenderKind.Object
            ? $"Open owner's profile for {SenderLabel}"
            : $"Open profile of {SenderLabel}";

        /// <summary>The single line shown in the transcript.</summary>
        public string DisplayText { get; }

        /// <summary>A spoken form that avoids punctuation-only cues and names the message kind.</summary>
        public string AccessibleText { get; }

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
            bool isHistory = false)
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
            var senderSuffix = BuildSenderSuffix(kind, senderKind);
            var contextPrefix = BuildContextPrefix(kind, contextName);
            var timestampText = settings.ShowTimestamps ? $"[{FormatTimestamp(timestamp, settings)}] " : "";
            var messagePrefix = $"{timestampText}{contextPrefix}{senderLabel}{senderSuffix} ";
            var display = $"{messagePrefix}{cleanText}";
            var accessible = settings.ShowTimestamps
                ? $"At {FormatSpokenTime(timestamp, settings)}, {SpokenPrefix(kind, senderLabel, senderKind, contextName)}{cleanText}"
                : $"{SpokenPrefix(kind, senderLabel, senderKind, contextName)}{cleanText}";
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
                senderSuffix,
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

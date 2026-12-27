using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One line over the world view.</summary>
    public sealed class WorldChatLine(ChatMessage message, string sender, string text, TimeSpan shownAt) : ObservableObject
    {
        private double _opacity = 1;

        public ChatMessage Message { get; } = message;

        public string Sender { get; } = sender;

        public string Text { get; } = text;

        public TimeSpan ShownAt { get; } = shownAt;

        public bool HasSender => Sender.Length > 0;

        public bool IsMessage { get; } = message.Kind is ChatMessageKind.Direct or ChatMessageKind.Group or ChatMessageKind.Conference;

        public bool IsProblem { get; } = message.Kind == ChatMessageKind.Error;

        public double Opacity { get => _opacity; set => SetProperty(ref _opacity, value); }

        public override string ToString() => HasSender ? $"{Sender} {Text}" : Text;
    }

    /// <summary>
    /// The newest chat lines for the world view, as the nearby chat toasts of the viewer: NearbyToastLifeTime 23 s, the
    /// last NearbyToastFadingTime 3 s of it fading (settings.xml:6002-6023).
    /// </summary>
    public sealed class WorldChatLineList
    {
        public const int MaximumLines = 8;
        public const int MaximumText = 400;
        public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(23);
        private static readonly TimeSpan s_fading = TimeSpan.FromSeconds(3);

        public ObservableCollection<WorldChatLine> Lines { get; } = [];

        /// <summary>Whether a line belongs over the world: comings and goings do not, nor what a name tag bubble shows already.</summary>
        public static bool Wants(WorldChatLineChoice choice, ConversationKind conversation, ChatMessage message, bool chatBubbles)
        {
            if (message.IsHistory == true || message.Kind == ChatMessageKind.Presence || message.Text.Length == 0)
            {
                return false;
            }

            return conversation switch
            {
                ConversationKind.Nearby => choice != WorldChatLineChoice.None && (chatBubbles == false || message.SenderKind != ChatSenderKind.Agent),
                ConversationKind.Direct => choice >= WorldChatLineChoice.NearbyAndMessages,
                _ => choice == WorldChatLineChoice.Everything,
            };
        }

        /// <param name="joinRepeats">Counts what an object says again in the line that still shows it.</param>
        public void Add(ChatMessage message, TimeSpan now, bool joinRepeats = false, Guid selfId = default)
        {
            if (joinRepeats)
            {
                for (var index = 0; index < Lines.Count; index++)
                {
                    if (message.TryJoin(Lines[index].Message, selfId) is { } joined)
                    {
                        Lines[index] = ToLine(joined, now);
                        return;
                    }
                }
            }

            while (Lines.Count >= MaximumLines)
            {
                Lines.RemoveAt(0);
            }

            Lines.Add(ToLine(message, now));
        }

        private static WorldChatLine ToLine(ChatMessage message, TimeSpan now)
        {
            var text = message.MessageText;
            if (text.Length > MaximumText)
            {
                var end = char.IsHighSurrogate(text[MaximumText - 1]) ? MaximumText - 1 : MaximumText;
                text = string.Concat(text.AsSpan(0, end), "…");
            }

            // What the viewer says itself needs no name
            var sender = message.SenderKind == ChatSenderKind.System && message.SenderLabel == "System"
                ? string.Empty
                : message is { IsOwn: true, Kind: ChatMessageKind.Direct, ContextName.Length: > 0 } ? $"To {message.ContextName}:"
                : $"{message.ContextPrefix}{message.SenderLabel}{message.SenderSuffix}";
            return new WorldChatLine(message, sender, text + message.RepeatsText, now);
        }

        /// <summary>Takes away what was shown long enough and fades what soon will be.</summary>
        public void Update(TimeSpan now)
        {
            // One that is still being repeated outlasts those below it
            for (var index = Lines.Count - 1; index >= 0; index--)
            {
                if (now - Lines[index].ShownAt >= Lifetime)
                {
                    Lines.RemoveAt(index);
                }
            }

            foreach (var line in Lines)
            {
                var left = Lifetime - (now - line.ShownAt);
                line.Opacity = left >= s_fading ? 1 : Math.Max(0.25, left / s_fading);
            }
        }
    }
}

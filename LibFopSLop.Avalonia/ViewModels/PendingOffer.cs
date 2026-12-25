namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>How an offer was answered.</summary>
    public enum OfferChoice
    {
        Accept,
        Decline,
        Block,
        AcceptAndOpen,
    }

    /// <summary>
    /// An offer notification that can wait for an answer (UserGiveItem, OfferFriendship, TeleportOffered, …). Its toast
    /// window can be closed without answering, and the offer then waits in the notification well's System list
    /// (LLScreenChannel::storeToast keeps closed toasts there; responding removes the notification). It is answered at
    /// most once, from whichever place the reader uses.
    /// </summary>
    public sealed class PendingOffer
    {
        private readonly Func<OfferChoice, Task> _respond;
        private int _answered;

        public PendingOffer(
            string notificationName,
            string title,
            string heading,
            string message,
            string detail,
            Func<OfferChoice, Task> respond)
        {
            NotificationName = notificationName;
            Title = title;
            Heading = heading;
            Message = message;
            Detail = detail;
            _respond = respond;
            ReceivedAt = DateTimeOffset.Now;
        }

        /// <summary>The official notification name, for the well and diagnostics.</summary>
        public string NotificationName { get; }

        public string Title { get; }

        public string Heading { get; }

        public string Message { get; }

        /// <summary>A secondary line (offline delivery, destination rating, asset type).</summary>
        public string Detail { get; }

        public DateTimeOffset ReceivedAt { get; }

        public string AcceptLabel { get; init; } = "Accept";

        public string DeclineLabel { get; init; } = "Decline";

        /// <summary>The second way to accept, which also opens what was accepted; null when there is nothing to open.</summary>
        public string? OpenLabel { get; init; }

        public bool ShowAccept { get; init; } = true;

        public bool ShowDecline { get; init; } = true;

        public bool ShowBlock { get; init; }

        /// <summary>Reports a failed response (the answer is not retried: the offer counts as answered).</summary>
        public Action<Exception>? OnError { get; init; }

        public bool IsAnswered => Volatile.Read(ref _answered) != 0;

        /// <summary>Raised once, on the UI thread, when the offer is answered (the toast and well row close).</summary>
        public event EventHandler<OfferChoice>? Answered;

        /// <summary>Answers the offer; later calls do nothing and return false.</summary>
        public async Task<bool> RespondAsync(OfferChoice choice)
        {
            if (Interlocked.Exchange(ref _answered, 1) != 0)
            {
                return false;
            }

            Answered?.Invoke(this, choice);
            try
            {
                await _respond(choice).ConfigureAwait(true);
            }
            catch (Exception exception) when (OnError is not null && exception is not OutOfMemoryException)
            {
                OnError(exception);
            }

            return true;
        }
    }
}

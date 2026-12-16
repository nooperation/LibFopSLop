using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// An independent, single-reader subscription. Dispose it when no longer needed.
    /// </summary>
    /// <remarks>
    /// By default a subscriber whose bounded queue is full is ended with an error (it "fell behind"), so it can
    /// resubscribe and rebuild derived state. <see cref="BufferOnOverflow"/> switches a subscription to keep every
    /// event instead: events that do not fit the bounded queue wait, in order, in an overflow queue the reader
    /// drains as it consumes. Only a subscriber that falls more than the overflow limit behind is still ended.
    /// </remarks>
    public sealed class EventSubscription<T> : IDisposable where T : ClientEvent
    {
        private readonly Channel<T> _channel;
        private readonly Action _unsubscribe;
        private readonly Lock _overflowGate = new();
        private Queue<T>? _overflow;
        private int _maximumBuffered;
        private int _peakBuffered;
        private long _overflowedEvents;
        private bool _completionPending;
        private Exception? _pendingError;

        internal EventSubscription(int capacity, Action unsubscribe)
        {
            _unsubscribe = unsubscribe;
            _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = true });
        }

        /// <summary>
        /// Keeps events that arrive while the bounded queue is full instead of ending the subscription, up to
        /// <paramref name="maximumBuffered"/> waiting events. Call it right after subscribing.
        /// </summary>
        public EventSubscription<T> BufferOnOverflow(int maximumBuffered = 262_144)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBuffered);
            lock (_overflowGate)
            {
                _maximumBuffered = maximumBuffered;
            }

            return this;
        }

        /// <summary>Events that did not fit the bounded queue and waited in the overflow queue (diagnostics).</summary>
        public long OverflowedEvents => Interlocked.Read(ref _overflowedEvents);

        /// <summary>Events currently waiting in the overflow queue.</summary>
        public int BufferedEvents
        {
            get
            {
                lock (_overflowGate)
                {
                    return _overflow?.Count ?? 0;
                }
            }
        }

        /// <summary>The largest overflow queue this subscription has held.</summary>
        public int PeakBufferedEvents => Volatile.Read(ref _peakBuffered);

        public async IAsyncEnumerable<T> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var reader = _channel.Reader;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    RefillFromOverflow();
                    yield return item;
                }
            }
        }

        /// <summary>Reads one event; a cancelled wait leaves queued events available to the next read.</summary>
        public ValueTask<T> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (_channel.Reader.TryRead(out var item))
            {
                RefillFromOverflow();
                return new ValueTask<T>(item);
            }

            return ReadSlowAsync(cancellationToken);
        }

        private async ValueTask<T> ReadSlowAsync(CancellationToken cancellationToken)
        {
            var item = await _channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            RefillFromOverflow();
            return item;
        }

        public void Dispose()
        {
            _unsubscribe();
        }

        internal bool Publish(ClientEvent update)
        {
            if (update is not T typed)
            {
                return true;
            }

            lock (_overflowGate)
            {
                if (_overflow is { Count: > 0 } waiting)
                {
                    // Keep order: once events wait, every later event queues behind them.
                    if (waiting.Count >= _maximumBuffered)
                    {
                        return false;
                    }

                    waiting.Enqueue(typed);
                    Interlocked.Increment(ref _overflowedEvents);
                    TrackPeak(waiting.Count);
                    DrainOverflowLocked();
                    return true;
                }

                if (_channel.Writer.TryWrite(typed))
                {
                    return true;
                }

                if (_maximumBuffered == 0)
                {
                    return false;
                }

                _overflow ??= new Queue<T>();
                _overflow.Enqueue(typed);
                Interlocked.Increment(ref _overflowedEvents);
                TrackPeak(_overflow.Count);
                return true;
            }
        }

        internal void Complete(Exception? error)
        {
            lock (_overflowGate)
            {
                if (_overflow is { Count: > 0 })
                {
                    // Deliver what is already buffered first; the reader completes the channel when it drains.
                    _completionPending = true;
                    _pendingError = error;
                    return;
                }
            }

            _channel.Writer.TryComplete(error);
        }

        private void RefillFromOverflow()
        {
            if (Volatile.Read(ref _overflow) is null)
            {
                return;
            }

            lock (_overflowGate)
            {
                DrainOverflowLocked();
            }
        }

        private void DrainOverflowLocked()
        {
            if (_overflow is not { } waiting)
            {
                return;
            }

            while (waiting.Count > 0 && _channel.Writer.TryWrite(waiting.Peek()))
            {
                waiting.Dequeue();
            }

            if (waiting.Count == 0 && _completionPending)
            {
                _completionPending = false;
                _channel.Writer.TryComplete(_pendingError);
                _pendingError = null;
            }
        }

        private void TrackPeak(int count)
        {
            if (count > _peakBuffered)
            {
                Volatile.Write(ref _peakBuffered, count);
            }
        }
    }

    /// <summary>
    /// Avatar appearance requests the viewer sends outside the outfit flow.
    /// </summary>
    public static class AvatarAppearanceRequests
    {
        /// <summary>
        /// Asks the agent's simulator to resend an avatar's AvatarAppearance (GenericMessage
        /// "avatartexturesrequest", LLAvatarPropertiesProcessor::sendAvatarTexturesRequest). The official
        /// viewer's ruth timer sends it for an avatar that stayed a cloud, or arrived without visual
        /// parameters, for 60-120 s (LLVOAvatar::updateRuthTimer / processAvatarAppearance). No reply is
        /// expected; a fresh AvatarAppearance arrives as a normal event if the simulator has one.
        /// </summary>
        public static Task RequestAvatarTexturesAsync(this SecondLifeClient client, Guid avatarId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (avatarId == Guid.Empty)
            {
                throw new ArgumentException("An avatar id is required.", nameof(avatarId));
            }

            var session = client.GetConnectedSession();
            var login = session.CurrentLogin ?? throw new InvalidOperationException("This operation requires a connected session.");
            var body = SimMessages.GenericMessage(login.Agent, login.Session, "avatartexturesrequest", [avatarId.ToString("D")]);
            return session.Objects.SendAsync(MessageId.GenericMessage, body, cancellationToken);
        }
    }

    internal sealed class ClientEventHub : ChannelWriter<ClientEvent>
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<long, Subscriber> _subscriptions = [];
        // Subscribers that accept each concrete event type, built on first publish and dropped whenever the
        // subscriber set changes. The viewer holds ~125 typed subscriptions; without this every event invoked
        // every subscription's delegate just for it to reject the type.
        private readonly Dictionary<Type, Subscriber[]> _subscribersByType = [];
        private readonly Channel<ClientEvent> _legacy = Channel.CreateBounded<ClientEvent>(new BoundedChannelOptions(512)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        private long _nextId;
        private bool _closed;

        internal ChannelReader<ClientEvent> Reader => _legacy.Reader;

        public EventSubscription<T> Subscribe<T>(int capacity) where T : ClientEvent
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                var id = ++_nextId;
                var subscription = new EventSubscription<T>(capacity, () => Unsubscribe(id));
                _subscriptions.Add(id, new Subscriber(id, typeof(T), subscription.Publish, subscription.Complete));
                _subscribersByType.Clear();
                return subscription;
            }
        }

        public override bool TryWrite(ClientEvent item)
        {
            lock (_gate)
            {
                if (_legacy.Writer.TryWrite(item) == false)
                {
                    return false;
                }

                var eventType = item.GetType();
                if (_subscribersByType.TryGetValue(eventType, out var subscribers) == false)
                {
                    subscribers = _subscriptions.Values.Where(candidate => candidate.EventType.IsAssignableFrom(eventType)).ToArray();
                    _subscribersByType[eventType] = subscribers;
                }

                var removed = false;
                foreach (var subscription in subscribers)
                {
                    if (subscription.Publish(item) == false && _subscriptions.Remove(subscription.Id) == true)
                    {
                        removed = true;
                        subscription.Complete(new InvalidOperationException("The event subscription fell behind. Subscribe again and rebuild any derived state."));
                    }
                }

                if (removed == true)
                {
                    _subscribersByType.Clear();
                }

                return true;
            }
        }

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
        {
            return _legacy.Writer.WaitToWriteAsync(cancellationToken);
        }

        public override bool TryComplete(Exception? error = null)
        {
            lock (_gate)
            {
                if (_closed == true)
                {
                    return false;
                }

                _closed = true;
                foreach (var subscription in _subscriptions.Values)
                {
                    subscription.Complete(error);
                }

                _subscriptions.Clear();
                _subscribersByType.Clear();
                return _legacy.Writer.TryComplete(error);
            }
        }

        private void Unsubscribe(long id)
        {
            lock (_gate)
            {
                if (_subscriptions.Remove(id, out var subscription))
                {
                    _subscribersByType.Clear();
                    subscription.Complete(null);
                }
            }
        }

        private sealed record Subscriber(long Id, Type EventType, Func<ClientEvent, bool> Publish, Action<Exception?> Complete);
    }
}

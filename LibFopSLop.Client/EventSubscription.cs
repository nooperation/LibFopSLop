using System.Threading.Channels;

namespace LibFopSLop.Client
{
    /// <summary>An independent, single-reader subscription. Dispose it when no longer needed.</summary>
    public sealed class EventSubscription<T> : IDisposable where T : ClientEvent
    {
        private readonly Channel<T> _channel;
        private readonly Action _unsubscribe;

        internal EventSubscription(int capacity, Action unsubscribe)
        {
            _unsubscribe = unsubscribe;
            _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = true });
        }

        public IAsyncEnumerable<T> ReadAllAsync(CancellationToken cancellationToken = default)
        {
            return _channel.Reader.ReadAllAsync(cancellationToken);
        }

        /// <summary>Reads one event; a cancelled wait leaves queued events available to the next read.</summary>
        public ValueTask<T> ReadAsync(CancellationToken cancellationToken = default)
        {
            return _channel.Reader.ReadAsync(cancellationToken);
        }

        public void Dispose()
        {
            _unsubscribe();
        }

        internal bool Publish(ClientEvent update)
        {
            return update is not T typed || _channel.Writer.TryWrite(typed);
        }

        internal void Complete(Exception? error)
        {
            _channel.Writer.TryComplete(error);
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

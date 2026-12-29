using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    internal enum ObjectUpdatePriority { Background, Nearby, Attachment }

    internal sealed class PendingObjectUpdates
    {
        private const int ForegroundBurst = 8;
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, LinkedListNode<ObjectChangedEvent>> _byId = [];
        private readonly LinkedList<ObjectChangedEvent>[] _queues = [new(), new(), new()];
        private int _foregroundServed;

        public int Count
        {
            get { lock (_gate) { return _byId.Count; } }
        }

        public bool Enqueue(ObjectChangedEvent change, ObjectUpdatePriority priority)
        {
            lock (_gate)
            {
                var queue = _queues[(int)priority];
                if (_byId.TryGetValue(change.Object.Id, out var node))
                {
                    node.Value = change;
                    if (node.List != queue)
                    {
                        node.List!.Remove(node);
                        queue.AddLast(node);
                    }

                    return true;
                }

                _byId.Add(change.Object.Id, queue.AddLast(change));
                return false;
            }
        }

        /// <summary>Queues a change unless one is waiting for that object already, which is then at least as new.</summary>
        public bool EnqueueMissing(ObjectChangedEvent change, ObjectUpdatePriority priority)
        {
            lock (_gate)
            {
                if (_byId.ContainsKey(change.Object.Id))
                {
                    return false;
                }

                _byId.Add(change.Object.Id, _queues[(int)priority].AddLast(change));
                return true;
            }
        }

        public ObjectChangedEvent? Dequeue()
        {
            lock (_gate)
            {
                var background = _queues[(int)ObjectUpdatePriority.Background].First;
                var foreground = _queues[(int)ObjectUpdatePriority.Attachment].First
                    ?? _queues[(int)ObjectUpdatePriority.Nearby].First;
                var node = background is not null && _foregroundServed >= ForegroundBurst
                    ? background : foreground ?? background;
                if (node is null)
                {
                    return null;
                }

                _foregroundServed = node == background ? 0 : Math.Min(_foregroundServed + 1, ForegroundBurst);
                node.List!.Remove(node);
                _byId.Remove(node.Value.Object.Id);
                return node.Value;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                foreach (var queue in _queues)
                {
                    queue.Clear();
                }

                _byId.Clear();
                _foregroundServed = 0;
            }
        }
    }
}

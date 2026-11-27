using System.Collections.Concurrent;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Signaled animation state for one object; a later message replaces the whole set.</summary>
    public sealed record ObjectAnimationState(Guid ObjectId, IReadOnlyDictionary<Guid, int> Animations)
    {
        public override string ToString()
        {
            return nameof(ObjectAnimationState);
        }
    }

    public sealed record ObjectAnimationSignaledEvent(ObjectAnimationState State) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int MaximumObjectAnimations = 128;
        private const int MaximumAnimatedObjects = 1024;
        private readonly ConcurrentDictionary<Guid, ObjectAnimationState> _objectAnimations = new();

        internal ObjectAnimationState? GetObjectAnimationState(Guid objectId)
        {
            return _objectAnimations.TryGetValue(objectId, out var state) ? state : null;
        }

        internal IReadOnlyList<ObjectAnimationState> GetObjectAnimationStates()
        {
            return _objectAnimations.Values.ToArray();
        }

        private void ObserveObjectAnimation(Packet packet)
        {
            if (SimMessages.TryReadObjectAnimation(packet.Body, MaximumObjectAnimations, out var senderId, out var animations) == false)
            {
                return;
            }

            if (_objectAnimations.ContainsKey(senderId) == false && _objectAnimations.Count >= MaximumAnimatedObjects)
            {
                return;
            }

            var signaled = new Dictionary<Guid, int>(animations.Length);
            foreach (var animation in animations)
            {
                signaled[animation.AnimationId] = animation.SequenceId;
            }

            var state = new ObjectAnimationState(senderId, signaled);
            _objectAnimations[senderId] = state;
            _events.TryWrite(new ObjectAnimationSignaledEvent(state));
        }
    }
}

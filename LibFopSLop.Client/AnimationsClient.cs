namespace LibFopSLop.Client
{
    public sealed record AvatarAnimationSignal(Guid Id, int Sequence, Guid? SourceObjectId);

    public sealed record AvatarAnimationState(Guid AvatarId, uint PacketSequence, IReadOnlyList<AvatarAnimationSignal> Animations);

    public sealed record AvatarAnimationStateEvent(AvatarAnimationState State) : ClientEvent;

    /// <summary>Local packet counters for avatar animation broadcasts; they describe reception, not playback.</summary>
    public sealed record AvatarAnimationDiagnostics(
        long RawPackets,
        long PacketsReceived,
        long DroppedUnknownAvatar,
        long DroppedCapacity,
        Guid? LastAvatarId,
        uint LastSequence);

    public sealed record AvatarAnimationTrackingLimitEvent(int Capacity) : ClientEvent;

    public sealed record AnimationUpdateUnconfirmedEvent(Guid AnimationId, bool Playing, string Code) : ClientEvent;

    public sealed class AnimationException : Exception
    {
        public AnimationException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class AnimationsClient
    {
        /// <summary>The viewer's default stand animation, used as the base pose when a character signals none.</summary>
        public static Guid StandAnimationId { get; } = new("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f");

        /// <summary>The viewer's built-in walk animation, selected locally from an avatar's observed speed.</summary>
        public static Guid WalkAnimationId { get; } = new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0");

        /// <summary>The viewer's built-in run animation, selected locally from an avatar's observed speed.</summary>
        public static Guid RunAnimationId { get; } = new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445");

        /// <summary>Local avatar-animation broadcast counters for diagnostics.</summary>
        public AvatarAnimationDiagnostics Diagnostics => _client.GetConnectedSession().GetAvatarAnimationDiagnostics();

        /// <summary>Latest signaled object-animation state for one animated object, or null when none has arrived.</summary>
        public ObjectAnimationState? GetObjectState(Guid objectId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            return _client.GetConnectedSession().GetObjectAnimationState(objectId);
        }

        /// <summary>Every animated object whose signaled state the simulator has reported, bounded to 1024 objects.</summary>
        public IReadOnlyList<ObjectAnimationState> GetObjectStates()
        {
            return _client.GetConnectedSession().GetObjectAnimationStates();
        }
        private readonly SecondLifeClient _client;

        internal AnimationsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>The latest server-signaled self state, or null before an animation update has been received.</summary>
        public AvatarAnimationState? GetObserved()
        {
            return _client.GetConnectedSession().GetObservedAnimations();
        }

        /// <summary>The latest signaled state for one avatar, or null when none has arrived.</summary>
        public AvatarAnimationState? GetObserved(Guid avatarId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            return _client.GetConnectedSession().GetObservedAnimationState(avatarId);
        }

        /// <summary>Every avatar whose signaled animation state the simulator has reported, bounded to 4096 avatars.</summary>
        public IReadOnlyList<AvatarAnimationState> GetObservedStates()
        {
            return _client.GetConnectedSession().GetObservedAnimationStates();
        }

        public Task<AvatarAnimationState> StartAsync(Guid animationId, CancellationToken cancellationToken = default)
        {
            return SetPlayingAsync(animationId, true, cancellationToken);
        }

        public Task<AvatarAnimationState> StopAsync(Guid animationId, CancellationToken cancellationToken = default)
        {
            return SetPlayingAsync(animationId, false, cancellationToken);
        }

        /// <summary>Sets one animation's signaled state, returning immediately if the latest known state already matches. Does not imply local rendering or asset availability.</summary>
        public Task<AvatarAnimationState> SetPlayingAsync(Guid animationId, bool playing, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(animationId, Guid.Empty);
            return _client.GetConnectedSession().SetAnimationPlayingAsync(animationId, playing, () => _client.Subscribe<AvatarAnimationStateEvent>(), cancellationToken);
        }

        /// <summary>
        /// Stops every signaled self animation except ground-sit and do-not-disturb, clears animation overrides,
        /// revokes region animation permissions when requested, and re-asserts the default stand pose.
        /// Completion means the packets were queued, not that the simulator acknowledged each change.
        /// </summary>
        public Task StopAllAsync(bool revokePermissions = true, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().StopAllAnimationsAsync(revokePermissions, cancellationToken);
        }
    }
}

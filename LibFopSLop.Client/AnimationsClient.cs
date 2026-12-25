namespace LibFopSLop.Client
{
    public sealed record AvatarAnimationSignal(Guid Id, int Sequence, Guid? SourceObjectId);

    public sealed record AvatarAnimationState(Guid AvatarId, uint PacketSequence, IReadOnlyList<AvatarAnimationSignal> Animations);

    public sealed record AvatarAnimationStateEvent(AvatarAnimationState State) : ClientEvent;
    /// <summary>One of the own avatar's animations that do not loop has run out, and the simulator was asked to stop it.</summary>
    public sealed record OwnAnimationEndedEvent(Guid AnimationId, TimeSpan Length) : ClientEvent;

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

        /// <summary>ANIM_AGENT_AWAY: the id other viewers use to show the "(Away)" tag and slump pose.</summary>
        public static Guid AwayAnimationId { get; } = new("fd037134-85d4-f241-72c6-4f42164fedee");

        /// <summary>ANIM_AGENT_DO_NOT_DISTURB: the id that drives the "Busy" name-tag state.</summary>
        public static Guid DoNotDisturbAnimationId { get; } = new("efcf670c-2d18-8128-973a-034ebc806b67");

        /// <summary>ANIM_AGENT_CUSTOMIZE ("turn_180"): the avatar turns to face the appearance camera (llanimationstates.cpp:55).</summary>
        public static Guid CustomizeAnimationId { get; } = new("038fcec9-5ebd-8a8e-0e2e-6e71a0a1ac53");

        /// <summary>ANIM_AGENT_CUSTOMIZE_DONE: played when appearance editing ends (llagent.cpp:2381-2382).</summary>
        public static Guid CustomizeDoneAnimationId { get; } = new("6883a61a-b27b-5914-a61e-dda118a9ee2c");

        /// <summary>
        /// Every built-in locomotion animation the simulator may signal as an avatar's base pose:
        /// the stand variants, walk/run variants (including female and crouch-walk), fly/flyslow and the
        /// hover variants (llanimationstates.cpp). Used to decide whether the renderer still needs its
        /// own speed-derived base.
        /// </summary>
        private static readonly HashSet<Guid> s_locomotionAnimations =
        [
            new("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f"), // stand
            new("15468e00-3400-bb66-cecc-646d7c14458e"), // stand_1
            new("370f3a20-6ca6-9971-848c-9a01bc42ae3c"), // stand_2
            new("42b46214-4b44-79ae-deb8-0df61424ff4b"), // stand_3
            new("f22fed8b-a5ed-2c93-64d5-bdd8b93c889f"), // stand_4
            new("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0"), // walk
            new("33339176-7ddc-9397-94a4-bf3403cbc8f5"), // walk_new
            new("f5fc7433-043d-e819-8298-f519a119b688"), // female_walk
            new("d60c41d2-7c24-7074-d3fa-6101cea22a51"), // female_walk_new
            new("05ddbff8-aaa9-92a1-2b74-8fe77a29b445"), // run
            new("1ab1b236-cd08-21e6-0cbc-0d923fc6eca2"), // run_new
            new("85995026-eade-5d78-d364-94a64512cb66"), // female_run_new
            new("47f5f6fb-22e5-ae44-f871-73aaaf4a6022"), // crouchwalk
            new("56e0ba0d-4a9f-7f27-6117-32f2ebbf6135"), // turnleft
            new("2d6daa51-3192-6794-8e2e-a15f8338ec30"), // turnright
            new("aec4610c-757f-bc4e-c092-c6e9caf18daf"), // fly
            new("2b5a38b2-5e00-3a97-a495-4c826bc443e6"), // flyslow
            new("4ae8016b-31b9-03bb-c401-b1ea941db41d"), // hover
            new("20f063ea-8306-2562-0b07-5c853b37b31e"), // hover_down
            new("62c5de58-cb33-5743-3d07-9e4cd4352864"), // hover_up
        ];

        /// <summary>True for the built-in locomotion animations the simulator signals as a base pose.</summary>
        public static bool IsLocomotionAnimation(Guid animationId)
        {
            return s_locomotionAnimations.Contains(animationId);
        }

        /// <summary>
        /// Whether a signaled set still needs the locally selected stand/walk/run base. AvatarAnimation
        /// carries a full state, and modern simulators include the server-side stand/walk/fly base in it
        /// (often an asset id that is not one of the viewer's built-ins, e.g. the server walk asset),
        /// so any non-empty set already poses the avatar. Adding a base on top of it would blend two
        /// equal-priority locomotion motions. Only an empty set falls back to our base; the official
        /// viewer likewise plays exactly the signaled set.
        /// </summary>
        public static bool NeedsBaseAnimation(IReadOnlyList<AvatarAnimationSignal> signals)
        {
            ArgumentNullException.ThrowIfNull(signals);
            return signals.Count == 0;
        }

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
        /// Queues starts and stops in one AgentAnimation message, without waiting for the simulator's echo. A message holds up
        /// to 255 of them.
        /// </summary>
        public Task RequestAsync(IReadOnlyList<(Guid Animation, bool Playing)> requests, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(requests);
            return requests.Count == 0
                ? Task.CompletedTask
                : _client.GetConnectedSession().SendAnimationRequestsAsync(requests, cancellationToken);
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

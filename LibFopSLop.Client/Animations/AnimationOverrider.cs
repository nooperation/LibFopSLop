namespace LibFopSLop.Client.Animations
{
    /// <summary>Where the avatar is, for the choices the signalled animations do not settle.</summary>
    public sealed record OverriderSurroundings(bool SitsOnObject = false, bool IsUnderWater = false, bool IsMouselook = false)
    {
        /// <summary>Whether an object is part of what the avatar sits on.</summary>
        public Func<Guid, bool>? IsPartOfSeat { get; init; }
    }

    /// <summary>
    /// Plays the user's own animations in place of the built-in ones. The simulator keeps signalling the built-in
    /// animation of what the avatar does; this answers with the replacements to start and stop, which everyone sees because
    /// they go out as ordinary AgentAnimation requests. It works out what should play from the present state each time, so a
    /// lost or late signal corrects itself with the next one. Not thread-safe.
    /// </summary>
    public sealed class AnimationOverrider
    {
        // The simulator echoes a request within a second; one it dropped is worth repeating, but not forever.
        private static readonly TimeSpan s_repeatAfter = TimeSpan.FromSeconds(6);
        private const int MaximumRepeats = 3;

        private readonly Func<int, int> _random;
        private readonly Dictionary<Guid, Request> _playing = [];
        private readonly Dictionary<OverrideState, int> _positions = [];
        private readonly Dictionary<OverrideState, TimeSpan> _changes = [];
        private readonly HashSet<OverrideState> _active = [];

        // Places picked by hand before their state came up
        private readonly HashSet<OverrideState> _picked = [];
        private AnimationOverrideSet? _set;

        private sealed class Request(TimeSpan at)
        {
            public TimeSpan At { get; set; } = at;
            public int Repeats { get; set; }
            public bool HasEnded { get; set; }
        }

        /// <param name="random">Answers a number from 0 up to (not including) its argument.</param>
        public AnimationOverrider(Func<int, int>? random = null)
        {
            _random = random ?? System.Random.Shared.Next;
        }

        /// <summary>The animations to use; null plays none. Update applies the change.</summary>
        public AnimationOverrideSet? Set
        {
            get => _set;
            set
            {
                if (ReferenceEquals(_set, value))
                {
                    return;
                }

                _set = value;
                _positions.Clear();
                _changes.Clear();
                _active.Clear();
                _picked.Clear();
            }
        }

        /// <summary>What the avatar does at the moment, or null before the first signal.</summary>
        public OverrideState? CurrentState { get; private set; }

        /// <summary>The ids this object started and has not stopped.</summary>
        public IReadOnlyCollection<Guid> Playing => _playing.Keys;

        /// <summary>The place in a state's list that plays, or played last.</summary>
        public int Position(OverrideState state)
        {
            return _positions.GetValueOrDefault(state);
        }

        public bool IsActive(OverrideState state)
        {
            return _active.Contains(state);
        }

        /// <summary>Forgets what plays without stopping it, for when the session has ended.</summary>
        public void Forget()
        {
            _playing.Clear();
            _active.Clear();
            _changes.Clear();
            CurrentState = null;
        }

        /// <summary>
        /// Moves the state in play to another place in its list; Update applies it. False when nothing is being replaced.
        /// </summary>
        public bool Move(int steps, TimeSpan now)
        {
            return CurrentState is { } state && _active.Contains(state) && MoveTo(state, Position(state) + steps, now);
        }

        /// <summary>Picks a place in a state's list, now or for the next time the state comes up.</summary>
        public bool MoveTo(OverrideState state, int position, TimeSpan now)
        {
            if (_set is not { } set || set.Has(state) == false)
            {
                return false;
            }

            var animations = set.For(state);
            var count = animations.Steps.Count;
            _positions[state] = ((position % count) + count) % count;
            if (_active.Contains(state))
            {
                ScheduleChange(state, animations, now);
            }
            else
            {
                _picked.Add(state);
            }

            return true;
        }

        /// <summary>An animation that does not loop has run out: it is not started again until its turn comes once more.</summary>
        public void Ended(Guid animationId)
        {
            if (_playing.TryGetValue(animationId, out var request))
            {
                request.HasEnded = true;
            }
        }

        /// <summary>
        /// Compares what should play with what does. Returns the requests to send, starts before stops so that the avatar does
        /// not drop into a built-in pose in between.
        /// </summary>
        public IReadOnlyList<(Guid Animation, bool Playing)> Update(
            IReadOnlyList<AvatarAnimationSignal> signals, OverriderSurroundings surroundings, TimeSpan now)
        {
            ArgumentNullException.ThrowIfNull(signals);
            ArgumentNullException.ThrowIfNull(surroundings);
            var wanted = new List<Guid>();
            var states = _set is null ? [] : WantedStates(_set, signals, surroundings);
            foreach (var state in states)
            {
                var animations = _set!.For(state);
                if (_active.Contains(state) == false)
                {
                    Enter(state, animations, now);
                }
                else if (animations.CycleSeconds <= 0 || _changes.TryGetValue(state, out var change) == false || change - now > CycleTime(animations))
                {
                    // The time was edited while the state plays
                    ScheduleChange(state, animations, now);
                }
                else if (now >= change)
                {
                    _positions[state] = NextPosition(state, animations);
                    ScheduleChange(state, animations, now);
                }

                // The list may have become shorter since
                var position = Math.Min(Position(state), animations.Steps.Count - 1);
                _positions[state] = position;
                wanted.AddRange(animations.Steps[position].Animations.Select(static animation => animation.AssetId).Where(static id => id != Guid.Empty));
            }

            _active.Clear();
            _active.UnionWith(states);
            return Requests(wanted, signals, now);
        }

        private List<OverrideState> WantedStates(AnimationOverrideSet set, IReadOnlyList<AvatarAnimationSignal> signals, OverriderSurroundings surroundings)
        {
            var states = new List<OverrideState>(3);
            if (signals.Count > 0)
            {
                CurrentState = StateOf(set, signals, surroundings);
            }

            if (CurrentState is { } current && IsReplaced(set, current, signals, surroundings))
            {
                states.Add(current);
            }

            if (set.Has(OverrideState.Typing) && signals.Any(static signal => OverrideStates.OfAnimation(signal.Id) == OverrideState.Typing))
            {
                states.Add(OverrideState.Typing);
            }

            if (set.Has(OverrideState.Always))
            {
                states.Add(OverrideState.Always);
            }

            return states;
        }

        /// <summary>The state of the built-in animation that started last.</summary>
        private OverrideState? StateOf(AnimationOverrideSet set, IReadOnlyList<AvatarAnimationSignal> signals, OverriderSurroundings surroundings)
        {
            OverrideState? newest = null;
            OverrideState? newestOwn = null;
            var newestSequence = int.MinValue;
            var newestOwnSequence = int.MinValue;
            foreach (var signal in signals)
            {
                if (OverrideStates.OfAnimation(signal.Id) is not { } state || state == OverrideState.Typing)
                {
                    continue;
                }

                // A set may use a built-in animation as a replacement; that one says nothing about the avatar unless it is alone
                if (_playing.ContainsKey(signal.Id))
                {
                    if (signal.Sequence >= newestOwnSequence)
                    {
                        newestOwn = state;
                        newestOwnSequence = signal.Sequence;
                    }
                }
                else if (signal.Sequence >= newestSequence)
                {
                    newest = state;
                    newestSequence = signal.Sequence;
                }
            }

            var found = newest ?? newestOwn;
            return surroundings.IsUnderWater && found is { } above && OverrideStates.UnderWater(above) is { } below && set.Has(below)
                ? below
                : found;
        }

        private static bool IsReplaced(
            AnimationOverrideSet set, OverrideState state, IReadOnlyList<AvatarAnimationSignal> signals, OverriderSurroundings surroundings)
        {
            if (set.Has(state) == false)
            {
                return false;
            }

            return state switch
            {
                OverrideState.Standing => set.NoStandsInMouselook == false || surroundings.IsMouselook == false,
                OverrideState.Sitting => set.ReplaceSits && (set.YieldToSeat == false || IsAnimatedBySeat(signals, surroundings) == false),
                // Some seats use the ground sit as their pose
                OverrideState.SittingOnGround => surroundings.SitsOnObject == false,
                _ => true,
            };
        }

        private static bool IsAnimatedBySeat(IReadOnlyList<AvatarAnimationSignal> signals, OverriderSurroundings surroundings)
        {
            return surroundings.IsPartOfSeat is { } isPartOfSeat
                && signals.Any(signal => signal.SourceObjectId is { } source && isPartOfSeat(source));
        }

        private void Enter(OverrideState state, OverrideStateAnimations animations, TimeSpan now)
        {
            if (_picked.Remove(state) == false)
            {
                if (_positions.ContainsKey(state) == false)
                {
                    _positions[state] = animations.Random ? _random(animations.Steps.Count) : 0;
                }
                else if (animations.Random || animations.CycleSeconds > 0)
                {
                    _positions[state] = NextPosition(state, animations);
                }
            }

            ScheduleChange(state, animations, now);
        }

        private int NextPosition(OverrideState state, OverrideStateAnimations animations)
        {
            var count = animations.Steps.Count;
            var position = Position(state);
            if (count < 2)
            {
                return 0;
            }

            // Any but the one that just played
            return animations.Random ? (position + 1 + _random(count - 1)) % count : (position + 1) % count;
        }

        private static TimeSpan CycleTime(OverrideStateAnimations animations)
        {
            return TimeSpan.FromSeconds(Math.Clamp(animations.CycleSeconds, 1, 86400));
        }

        private void ScheduleChange(OverrideState state, OverrideStateAnimations animations, TimeSpan now)
        {
            if (animations.CycleSeconds > 0 && animations.Steps.Count > 1)
            {
                _changes[state] = now + CycleTime(animations);
            }
            else
            {
                _changes.Remove(state);
            }
        }

        private List<(Guid, bool)> Requests(List<Guid> wanted, IReadOnlyList<AvatarAnimationSignal> signals, TimeSpan now)
        {
            var requests = new List<(Guid, bool)>();
            foreach (var id in wanted.Distinct())
            {
                if (_playing.TryGetValue(id, out var request) == false)
                {
                    _playing[id] = new Request(now);
                    requests.Add((id, true));
                }
                else if (signals.Any(signal => signal.Id == id))
                {
                    request.At = now;
                    request.Repeats = 0;
                }
                else if (request.HasEnded == false && request.Repeats < MaximumRepeats && now - request.At >= s_repeatAfter)
                {
                    request.At = now;
                    request.Repeats++;
                    requests.Add((id, true));
                }
            }

            foreach (var id in _playing.Keys.Where(id => wanted.Contains(id) == false).ToArray())
            {
                _playing.Remove(id);
                requests.Add((id, false));
            }

            return requests;
        }
    }
}

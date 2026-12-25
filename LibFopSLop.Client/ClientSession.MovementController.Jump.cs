using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private sealed partial class MovementController
        {
            private const uint FinishAnimation = 1 << 15;
            private static readonly Guid s_preJump = new("7a4e87fe-de39-6fcb-6223-024b00893244");
            private static readonly Guid s_airborneJump = new("2305bd75-1ca9-b03b-1faa-b176b8a8c49e");
            private static readonly Guid s_land = new("7a17b059-12b2-41b1-570a-186368b6aa6f");
            private static readonly Guid s_mediumLand = new("f4f00d6e-b9fe-9292-f4cb-0ae06ea58d57");
            private static readonly Guid s_standUp = new("3da1d753-028a-5446-24f3-9c9b856d9422");
            private static readonly TimeSpan s_recentJump = TimeSpan.FromSeconds(1);

            // Animation duration minus ease-out, as used by LLMotionController. The airborne jump loops.
            private static readonly Dictionary<Guid, TimeSpan> s_motionStopTimes = new()
            {
                [s_preJump] = TimeSpan.FromMilliseconds(133.333),
                [s_land] = TimeSpan.FromMilliseconds(400),
                [s_mediumLand] = TimeSpan.FromMilliseconds(1114.266),
                [s_standUp] = TimeSpan.FromMilliseconds(2400),
            };

            private readonly Dictionary<Guid, AnimationPlayback> _motionPlayback = [];
            private TimeSpan? _lastGroundJumpInput;
            private AvatarJumpPhase _jumpPhase;

            public static bool EndsAnimation(Guid animationId) => s_motionStopTimes.ContainsKey(animationId);

            public void ObserveJumpAnimations(SimAnimation[] animations)
            {
                UpdateJumpPhase(animations);
                foreach (var id in _motionPlayback.Keys.ToArray())
                {
                    if (Array.Exists(animations, animation => animation.Id == id) == false)
                    {
                        _motionPlayback.Remove(id);
                    }
                }

                foreach (var animation in animations)
                {
                    var id = animation.Id;
                    if (s_motionStopTimes.ContainsKey(id) == false || (_motionPlayback.TryGetValue(id, out var active) && active.Sequence == animation.Sequence))
                    {
                        continue;
                    }

                    _motionPlayback[id] = new AnimationPlayback(animation.Sequence, session.Now);
                }
            }

            private void UpdateJumpPhase(SimAnimation[] animations)
            {
                var phase = AvatarJumpPhase.Inactive;
                if (Array.Exists(animations, animation => animation.Id == s_land || animation.Id == s_mediumLand || animation.Id == s_standUp) == true)
                {
                    phase = AvatarJumpPhase.Landing;
                }
                else if (Array.Exists(animations, animation => animation.Id == s_airborneJump) == true)
                {
                    phase = AvatarJumpPhase.Airborne;
                }
                else if (Array.Exists(animations, animation => animation.Id == s_preJump) == true)
                {
                    phase = AvatarJumpPhase.Preparing;
                }

                if (phase != _jumpPhase)
                {
                    _jumpPhase = phase;
                    session._events.TryWrite(new AvatarJumpPhaseEvent(phase));
                }
            }

            private void TickJumpAnimations(LoginData login, Movement movement, TimeSpan now)
            {
                var finish = false;
                foreach (var entry in _motionPlayback)
                {
                    var id = entry.Key;
                    var playback = entry.Value;
                    if (playback.StopSent == true || now - playback.Started < s_motionStopTimes[id])
                    {
                        continue;
                    }

                    // The pre-jump only finishes once upward input has been released.
                    if (id == s_preJump && (_heldControls & MovementControls.Up) != 0)
                    {
                        continue;
                    }

                    if (ShouldFinishAnimation(id, now) == true)
                    {
                        finish = true;
                    }

                    session._circuit.Send(MessageId.AgentAnimation, SimMessages.StopAnimation(login.Agent, login.Session, id), true, false, now);
                    playback.StopSent = true;
                }

                if (finish == true)
                {
                    _repeatNeutral = true;
                    SendAgentUpdate(login, movement, false, FinishAnimation);
                }
            }

            private bool ShouldFinishAnimation(Guid id, TimeSpan now)
            {
                if (id == s_standUp)
                {
                    return true;
                }

                if ((_heldControls & MovementControls.Up) != 0)
                {
                    return false;
                }

                if (id == s_preJump)
                {
                    return true;
                }

                var recentJump = _lastGroundJumpInput is { } lastInput && now - lastInput < s_recentJump;
                return (id == s_land || id == s_mediumLand) && recentJump == false;
            }

            private sealed record AnimationPlayback(int Sequence, TimeSpan Started)
            {
                public bool StopSent { get; set; }
            }
        }
    }
}

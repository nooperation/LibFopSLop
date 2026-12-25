using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Turning to face someone, and bringing everyone's looping animations into step.</summary>
    public sealed partial class MainViewModel
    {
        public async Task TurnTowardResidentAsync(Guid agentId, string name)
        {
            if (_session.Client is not { } client || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            if (IsSeated)
            {
                SayTurned("Stand up first, then turn.");
                return;
            }

            name = RlvContactName(agentId, name);
            if (client.Avatar.Location is not { } location || TryGetResidentGlobalPosition(agentId, out var target) == false)
            {
                SayTurned($"The position of {name} is not known.");
                return;
            }

            var offset = target - ToGlobal(location.RegionHandle, location.Position);
            var direction = new Vector3(offset.X, offset.Y, 0f);
            if (direction.LengthSquared() < 0.01f)
            {
                SayTurned($"{name} stands where you are.");
                return;
            }

            try
            {
                if (_isMouselook)
                {
                    // The view's own yaw moves with it, or the next look update would turn the avatar back
                    _mouselookYaw = MathF.Atan2(direction.Y, direction.X);
                    await PushMouselookLookAsync(client).ConfigureAwait(true);
                }
                else
                {
                    await client.Movement.TurnTowardAsync(Vector3.Normalize(direction), _sessionLifetime.Token).ConfigureAwait(true);
                }

                DiagnosticsHub.Record("turn-toward", "Avatar turned.", new { agentId, yaw = MathF.Atan2(direction.Y, direction.X), distance = direction.Length() });
                SayTurned($"Facing {name}.");
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Faces a compass direction exactly: 0 is north, 90 is east.</summary>
        public async Task TurnToHeadingAsync(float degrees)
        {
            if (_session.Client is null)
            {
                return;
            }

            if (IsSeated)
            {
                SayTurned("Stand up first, then turn.");
                return;
            }

            try
            {
                await ApplyRlvRotationAsync(degrees * MathF.PI / 180f).ConfigureAwait(true);
                SayTurned($"Facing {CompassHeading.Describe(degrees)}.");
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public Task TurnToNearestPersonAsync()
        {
            var nearest = _session.Client is { } client
                ? NearbyAvatars
                    .Where(person => person.AgentId != _selfId && TryGetResidentGlobalPosition(person.AgentId, out _))
                    .MinBy(person => TryGetResidentGlobalPosition(person.AgentId, out var position) ? HorizontalDistanceToSelf(client, position) : double.MaxValue)
                : null;
            if (nearest is null)
            {
                SayTurned("Nobody is near.");
                return Task.CompletedTask;
            }

            return TurnTowardResidentAsync(nearest.AgentId, nearest.FormattedName);
        }

        private void SayTurned(string text)
        {
            MovementStatus = text;
            Announcer.Announce(text, AnnouncementPriority.Polite);
        }

        /// <summary>
        /// Starts the looping animations of every avatar at the same moment, here only. Everyone's arrive at their own
        /// time, so two people dancing the same dance are seldom in step. One that plays once is left alone.
        /// </summary>
        public void RestartAvatarAnimations()
        {
            RunAvatarStateOrDefer(() =>
            {
                var now = Stopwatch.GetTimestamp();
                var restarted = 0;
                foreach (var (avatarId, playback) in _avatarAnimationPlaybacks.ToArray())
                {
                    _avatarAnimationPlaybacks[avatarId] = new AvatarAnimationPlayback(
                        playback.Animations.Select(entry => entry.Animation.Loop ? entry with { StartedTimestamp = now } : entry).ToArray());
                    restarted += playback.Animations.Count(static entry => entry.Animation.Loop);
                }

                DiagnosticsHub.Record("avatar-animation", "Looping animations restarted together.", new { avatars = _avatarAnimationPlaybacks.Count, restarted });
            });
        }
    }
}

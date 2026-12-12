using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// A received POINTAT row that poses the source avatar's arm. The target id and offset are the
        /// official TypeData fields; targetType is SELECT or GRAB (NONE clears and removes the entry).
        /// </summary>
        private sealed record AvatarPointAtState(Guid TargetId, Vector3 LocalOffset, byte TargetType);

        /// <summary>
        /// Per-avatar editing-pose blend: the lagged target position (TARGET_LAG_HALF_LIFE 0.1 s), the
        /// last solved joint rotations and the ease-out clock (EDITING_EASEOUT_DURATION 0.5 s).
        /// </summary>
        private sealed class AvatarPointAtBlend
        {
            public Vector3 SmoothTarget;
            public bool HasSmoothTarget;
            public long LastTargetTimestamp;
            public long EaseOutStarted;
            public bool HasSolved;
            public int ShoulderIndex;
            public int ElbowIndex;
            public int WristIndex;
            public Quaternion Shoulder;
            public Quaternion Elbow;
            public Quaternion Wrist;
        }

        private readonly Dictionary<Guid, AvatarPointAtState> _avatarPointAt = new();
        private readonly Dictionary<Guid, AvatarPointAtBlend> _avatarPointAtBlends = new();
        private readonly HashSet<Guid> _avatarPointAtSolved = new();
        private readonly Dictionary<Guid, string> _avatarPointAtFailure = new();

        /// <summary>
        /// Head-joint height above the avatar root for a POINTAT avatar target. LLHUDEffectPointAt uses
        /// the target's mHeadp world position; the scene root only carries the region position, so aim
        /// at a typical head height instead of the feet.
        /// </summary>
        private const float AvatarPointAtHeadHeight = 1.6f;

        /// <summary>
        /// ViewerEffect rows received from the simulator, converted into the render scene's frame.
        /// The viewport consumes this store each frame; POINTAT rows instead pose the source avatar's
        /// arm through <see cref="HandlePointAtEffect"/>, and the other non-spiral types are dropped.
        /// </summary>
        public WorldViewerEffectStore ViewerEffects { get; } = new();

        private void HandleViewerEffect(ViewerEffectReceivedEvent received)
        {
            var effect = received.Effect;
            if (effect.Type == SimMessages.ViewerEffectPointAt)
            {
                HandlePointAtEffect(effect);
                return;
            }

            if (effect.Type == SimMessages.ViewerEffectResetSkeleton)
            {
                HandleResetSkeletonEffect(effect);
                return;
            }

            if (WorldViewerEffectKinds.IsSpiralFamily(effect.Type) == false)
            {
                return;
            }

            var location = Client?.Avatar.Location;
            if (location is null)
            {
                return;
            }

            // Child-agent circuits deliver effects for neighbouring regions; shift them into the
            // agent region's scene frame like streamed objects and avatars.
            var position = received.RegionPosition;
            if (received.RegionHandle != location.RegionHandle)
            {
                if (WorldTerrainCoordinates.TryGetSceneOffset(location.RegionHandle, received.RegionHandle, out var offset) == false)
                {
                    return;
                }

                position += offset;
            }

            ViewerEffects.Add(new WorldViewerEffect
            {
                EffectId = effect.EffectId,
                Type = effect.Type,
                Duration = effect.Duration,
                Color = effect.Color,
                SourceId = effect.SourceId,
                TargetId = effect.TargetId,
                Position = position,
                HasPosition = effect.HasGlobalPosition,
            });
        }

        /// <summary>
        /// Tracks incoming POINTAT rows so the avatar animation tick can pose the source avatar's arm
        /// (LLHUDEffectPointAt::unpackData -> ANIM_AGENT_EDITING + PointAtPoint animation data). A clear
        /// is the official NONE row with a null target; position-only rows (no target object) are not
        /// posed, matching the object-target selection hints the official viewer sends.
        /// </summary>
        private void HandlePointAtEffect(SimViewerEffect effect)
        {
            if (SimMessages.TryReadPointAtEffectData(
                effect.TypeData,
                out var sourceId,
                out var targetId,
                out var x,
                out var y,
                out var z,
                out var targetType) == false
                || sourceId == Guid.Empty)
            {
                return;
            }

            if (targetType == SimMessages.PointAtTargetNone || targetId == Guid.Empty)
            {
                _avatarPointAt.Remove(sourceId);
                return;
            }

            _avatarPointAt[sourceId] = new AvatarPointAtState(
                targetId,
                new Vector3((float)x, (float)y, (float)z),
                targetType);
        }

        /// <summary>
        /// Applies an incoming RESET_SKELETON row. LLHUDEffectResetSkeleton::update only resets when the
        /// source avatar owns the target (or the effect originated locally); the simulator relays these
        /// rows to nearby viewers, so enforce the same check.
        /// </summary>
        private void HandleResetSkeletonEffect(SimViewerEffect effect)
        {
            if (SimMessages.TryReadResetSkeletonEffectData(effect.TypeData, out var targetId, out var resetAnimations) == false)
            {
                return;
            }

            var sourceId = effect.AgentId;
            if (sourceId == Guid.Empty)
            {
                return;
            }

            if (targetId == Guid.Empty)
            {
                targetId = sourceId;
            }

            if (targetId != sourceId)
            {
                return;
            }

            ResetAvatarSkeleton(targetId, resetAnimations);
        }

        /// <summary>
        /// Applies a skeleton reset for one avatar (LLVOAvatar::resetSkeleton): drops any point-at pose
        /// and the derived skeleton/pose caches so the next tick rebuilds them, and for a reset with
        /// animations flushes the playing motions. Self stops every animation on the simulator like
        /// gAgent.stopCurrentAnimations, which also propagates the stop to other viewers.
        /// </summary>
        public void ResetAvatarSkeleton(Guid avatarId, bool resetAnimations)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            _avatarPointAt.Remove(avatarId);
            _avatarPointAtBlends.Remove(avatarId);
            _avatarPointAtSolved.Remove(avatarId);
            _avatarPointAtFailure.Remove(avatarId);

            // Drop the derived pose state so the next tick rebuilds the skeleton, joint overrides and
            // attachment frames from the appearance and the current motion set.
            _avatarJointOverrides.Remove(avatarId);
            _avatarJointOverrideSignatures.Remove(avatarId);
            _avatarBlendedSamples.Remove(avatarId);
            _avatarMotionSamples.Remove(avatarId);
            _avatarAttachmentFrames.Remove(avatarId);

            if (resetAnimations == false)
            {
                DiagnosticsHub.Record("avatar-reset", "Avatar skeleton reset.", new { avatarId, resetAnimations });
                return;
            }

            _avatarAnimationPlaybacks.Remove(avatarId);
            _avatarAnimationPending.Remove(avatarId);
            _avatarAnimationNextAttempt.Remove(avatarId);
            if (avatarId == _selfId)
            {
                if (Client is { } client)
                {
                    _ = StopSelfAnimationsAsync(client);
                }
            }
            else
            {
                // Non-self: flush the motions and restart the simulator's signaled set.
                var signals = _avatarAnimationSignals.GetValueOrDefault(avatarId) ?? Array.Empty<AvatarAnimationSignal>();
                RequestAvatarAnimations(avatarId, signals);
            }

            DiagnosticsHub.Record("avatar-reset", "Avatar skeleton and animations reset.", new
            {
                avatarId,
                resetAnimations,
                self = avatarId == _selfId,
            });
        }

        /// <summary>The self avatar menu's "Stop animations" (gAgent.stopCurrentAnimations).</summary>
        public async Task StopSelfAnimationsAsync()
        {
            if (Client is { } client)
            {
                await StopSelfAnimationsAsync(client).ConfigureAwait(true);
            }
        }

        private async Task StopSelfAnimationsAsync(SecondLifeClient client)
        {
            try
            {
                await client.Animations.StopAllAsync(revokePermissions: false, _sessionLifetime.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
            {
                // A closing session must not fault the reset.
            }
        }

        /// <summary>
        /// The avatar menu action: for self, broadcast RESET_SKELETON so nearby viewers drop the
        /// skeleton and stop animations, then apply it locally; a remote avatar resets locally only, as
        /// LLAvatarResetSkeleton does in llviewermenu.cpp.
        /// </summary>
        public async Task ResetAvatarSkeletonAsync(Guid avatarId, bool resetAnimations)
        {
            if (avatarId == Guid.Empty)
            {
                return;
            }

            if (avatarId == _selfId && Client is { } client)
            {
                try
                {
                    await client.Effects.SendResetSkeletonAsync(avatarId, resetAnimations, _sessionLifetime.Token).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
                {
                }
            }

            ResetAvatarSkeleton(avatarId, resetAnimations);
        }

        /// <summary>
        /// Broadcasts the selection/grab point-at hint (LL_HUD_EFFECT_POINTAT) for the object under the
        /// click, or clears it when <paramref name="targetObjectId"/> is empty. LLSelectMgr::updatePointAt
        /// and LLToolGrabBase::handleObjectHit do the same; the EnableSelectionHints preference (default
        /// true) gates it, and the client keeps the effect id stable and throttles position updates.
        /// </summary>
        public void UpdatePointAt(Guid targetObjectId, Vector3 localOffset, bool grab)
        {
            if (_settings.WorldSelectionHints == false)
            {
                return;
            }

            // LLAgentCamera::setPointAt applies the hint to the local avatar immediately, before the
            // simulator relays it to nearby viewers, so the third-person view shows our own arm pointing.
            var selfId = _selfId;
            if (selfId != Guid.Empty)
            {
                if (targetObjectId == Guid.Empty)
                {
                    _avatarPointAt.Remove(selfId);
                }
                else
                {
                    _avatarPointAt[selfId] = new AvatarPointAtState(
                        targetObjectId,
                        localOffset,
                        grab ? SimMessages.PointAtTargetGrab : SimMessages.PointAtTargetSelect);
                }
            }

            var client = Client;
            if (client is null)
            {
                return;
            }

            _ = SendPointAtAsync(client, targetObjectId, localOffset, grab);
        }

        private static async Task SendPointAtAsync(SecondLifeClient client, Guid targetObjectId, Vector3 localOffset, bool grab)
        {
            try
            {
                if (targetObjectId == Guid.Empty)
                {
                    await client.Effects.ClearPointAtAsync().ConfigureAwait(false);
                    return;
                }

                await client.Effects.PointAtAsync(
                    targetObjectId,
                    localOffset,
                    grab ? ViewerEffectPointAtTarget.Grab : ViewerEffectPointAtTarget.Select).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
            {
                // Selection hints are cosmetic; a closing session must not fault the UI.
            }
        }

        /// <summary>
        /// Diagnostics: injects an effect locally so the renderer can be exercised without another
        /// viewer. Positions are region-local scene coordinates.
        /// </summary>
        public Guid SpawnViewerEffect(
            byte type,
            Guid sourceId,
            Guid targetId,
            Vector3 position,
            Vector4 color,
            float duration,
            bool hasPosition)
        {
            var effectId = Guid.NewGuid();
            ViewerEffects.Add(new WorldViewerEffect
            {
                EffectId = effectId,
                Type = type,
                Duration = Math.Max(0, duration),
                Color = color,
                SourceId = sourceId,
                TargetId = targetId,
                Position = position,
                HasPosition = hasPosition,
            });
            return effectId;
        }

        /// <summary>Diagnostics snapshot of the active effects in scene coordinates.</summary>
        public object[] CaptureViewerEffects()
        {
            var effects = ViewerEffects.Capture();
            var rows = new object[effects.Length];
            for (var index = 0; index < effects.Length; index++)
            {
                var effect = effects[index];
                rows[index] = new
                {
                    id = effect.EffectId,
                    type = effect.Type,
                    duration = effect.Duration,
                    color = new[] { effect.Color.X, effect.Color.Y, effect.Color.Z, effect.Color.W },
                    sourceId = effect.SourceId,
                    targetId = effect.TargetId,
                    position = new[] { effect.Position.X, effect.Position.Y, effect.Position.Z },
                    hasPosition = effect.HasPosition,
                };
            }

            return rows;
        }
    }
}

using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Avalonia.Character;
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
        /// One received LOOK_AT row (llhudeffectlookat.cpp): the target object and an object-local
        /// offset, or a region-space position when the effect carried no target object. The type is
        /// the ELookAtType byte, which selects the attention behaviour and target-rotation rule.
        /// </summary>
        private sealed record AvatarLookAtState(Guid TargetId, Vector3 Offset, bool IsGlobalPosition, byte TargetType);

        private readonly Dictionary<Guid, AvatarLookAtState> _avatarLookAt = new();
        private readonly Dictionary<Guid, SecondLifeHeadMotionState> _avatarHeadMotions = new();
        private readonly Dictionary<Guid, SecondLifeEyeMotionState> _avatarEyeMotions = new();
        private readonly Dictionary<Guid, long> _avatarLookAtFadeOuts = new();

        /// <summary>
        /// A cleared look-at keeps easing the head toward the body for this long, matching the
        /// 0.15 s fade of the official head motion instead of snapping back in one rebuild.
        /// </summary>
        private const float LookAtFadeOutSeconds = 0.25f;

        /// <summary>Diagnostics snapshot of the retained LOOK_AT rows (see the /lookat endpoint).</summary>
        public readonly record struct WorldAvatarLookAtSnapshot(
            Guid AvatarId,
            Guid TargetId,
            byte TargetType,
            bool UsesObjectTarget,
            bool HasHeadMotion);

        /// <summary>
        /// Head-joint height above the avatar root for a POINTAT avatar target. LLHUDEffectPointAt uses
        /// the target's mHeadp world position; the scene root only carries the region position, so aim
        /// at a typical head height instead of the feet.
        /// </summary>
        private const float AvatarPointAtHeadHeight = 1.6f;

        /// <summary>
        /// ViewerEffect rows received from the simulator, converted into the render scene's frame.
        /// The viewport consumes this store each frame; POINTAT rows pose the source avatar's arm
        /// through <see cref="HandlePointAtEffect"/>, LOOKAT rows turn the source avatar's head
        /// through <see cref="HandleLookAtEffect"/>, and the other non-spiral types are dropped.
        /// </summary>
        public WorldViewerEffectStore ViewerEffects { get; } = new();

        /// <summary>
        /// LLToolPie::showVisualContextMenuEffect (lltoolpie.cpp:2014-2021): a 0.25 s SPHERE at the pick point when
        /// walk_to/teleport_to fires or the land/object pie opens. <paramref name="regionPosition"/> is SL region-local.
        /// </summary>
        public void ShowVisualContextMenuEffect(Vector3 regionPosition)
        {
            BroadcastSpiralEffect(SimMessages.ViewerEffectSphere, Guid.Empty, Guid.Empty, regionPosition, 0.25f, "show-pie");
        }

        /// <summary>
        /// One of the official user-action effects (VEFFECT sites: give inventory, delete, take, rez, teleport, pie).
        /// Like LLHUDManager::createViewerEffect(type, send_to_sim=true) it is drawn locally at once and sent to the
        /// simulator for nearby residents, both under one effect id so a relayed copy replaces the local one. The
        /// colour is the White EffectColor. <paramref name="regionPosition"/> is SL region-local (agent region) or null
        /// for a source-to-target beam. Sending is fire-and-forget: effects are cosmetic.
        /// </summary>
        internal void BroadcastSpiralEffect(byte type, Guid sourceId, Guid targetId, Vector3? regionPosition, float duration, string reason)
        {
            if (Client is not { } client || client.Avatar.Location is not { } location)
            {
                return;
            }

            var effectId = Guid.NewGuid();
            var position = regionPosition ?? Vector3.Zero;
            ViewerEffects.Add(new WorldViewerEffect
            {
                EffectId = effectId,
                Type = type,
                Duration = duration,
                Color = Vector4.One,
                SourceId = sourceId,
                TargetId = targetId,
                Position = position,
                HasPosition = regionPosition.HasValue,
            });
            var globalPosition = regionPosition is { } local
                ? new Vector3((location.RegionHandle >> 32) + local.X, (location.RegionHandle & 0xFFFF_FFFF) + local.Y, local.Z)
                : Vector3.Zero;
            DiagnosticsHub.Record("viewer-effect", "User-action effect sent.", new
            {
                reason,
                type,
                effectId,
                sourceId,
                targetId,
                position = regionPosition is { } p ? new[] { p.X, p.Y, p.Z } : null,
                duration,
            });
            _ = SendSpiralEffectAsync(client, type, effectId, sourceId, targetId, globalPosition, duration);
        }

        /// <summary>
        /// The derez effects: take, take copy and return send a POINT at each object (derez_objects,
        /// llviewermenu.cpp:5164-5168, default 1 s); delete sends one POINT at the selection centre lasting
        /// 0.5 s + prims/64 (llselectmgr.cpp:4278-4290). Attachments and HUD objects send none.
        /// </summary>
        internal void EmitDeRezEffects(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination)
        {
            if (Client is not { } client || objectIds.Count == 0)
            {
                return;
            }

            var wanted = new HashSet<Guid>(objectIds);
            var sum = Vector3.Zero;
            var roots = 0;
            var prims = 0;
            foreach (var snapshot in client.Objects.GetObserved())
            {
                if (wanted.Contains(snapshot.Id) == false || snapshot.ParentLocalId != 0 || snapshot.Position is not { } position)
                {
                    continue;
                }

                if (destination == ObjectDeRezDestination.Trash)
                {
                    sum += position;
                    roots++;
                    prims += Math.Max(1, snapshot.LinksetPrimCount ?? 1);
                }
                else
                {
                    BroadcastSpiralEffect(SimMessages.ViewerEffectPoint, Guid.Empty, Guid.Empty, position, 1f, "derez");
                }
            }

            if (roots > 0)
            {
                BroadcastSpiralEffect(SimMessages.ViewerEffectPoint, Guid.Empty, Guid.Empty, sum / roots, 0.5f + prims / 64f, "delete");
            }
        }

        private async Task SendSpiralEffectAsync(SecondLifeClient client, byte type, Guid effectId, Guid sourceId, Guid targetId, Vector3 globalPosition, float duration)
        {
            try
            {
                await client.Effects.SendSpiralAsync(type, effectId, sourceId, targetId, globalPosition, duration, cancellationToken: _sessionLifetime.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
            {
                // Cosmetic: a closing or reconnecting session drops the effect.
            }
        }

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

            if (effect.Type == SimMessages.ViewerEffectLookAt)
            {
                HandleLookAtEffect(received);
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
            lock (_avatarStateLock)
            {
                HandlePointAtEffectCore(effect);
            }
        }

        private void HandlePointAtEffectCore(SimViewerEffect effect)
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
        /// Tracks incoming LOOK_AT rows (llhudeffectlookat.cpp): the effect names the source avatar
        /// and either a target object with an object-local offset or a global target position. The
        /// head motion consumes the state every avatar tick; NONE/CLEAR remove it and start the
        /// fade-out. The client pre-converts a targetless position to region-local metres.
        /// </summary>
        private void HandleLookAtEffect(ViewerEffectReceivedEvent received)
        {
            if (TryEnterAvatarState() == false)
            {
                DeferLookAtEffect(received);
                return;
            }

            try
            {
                HandleLookAtEffectCore(received);
            }
            finally
            {
                ExitAvatarState();
            }
        }

        // Separate method so the closure is only allocated when the animation worker holds the lock.
        private void DeferLookAtEffect(ViewerEffectReceivedEvent received)
        {
            DeferAvatarState(() => HandleLookAtEffectCore(received));
        }

        private void HandleLookAtEffectCore(ViewerEffectReceivedEvent received)
        {
            var effect = received.Effect;
            if (SimMessages.TryReadLookAtEffectData(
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

            if (targetType is SimMessages.LookAtTargetNone or SimMessages.LookAtTargetClear)
            {
                RemoveAvatarLookAt(sourceId);
                return;
            }

            if (targetId == Guid.Empty)
            {
                var position = received.RegionPosition;
                var location = Client?.Avatar.Location;
                if (location is not null && received.RegionHandle != location.RegionHandle)
                {
                    if (WorldTerrainCoordinates.TryGetSceneOffset(location.RegionHandle, received.RegionHandle, out var offset) == false)
                    {
                        return;
                    }

                    position += offset;
                }

                _avatarLookAt[sourceId] = new AvatarLookAtState(Guid.Empty, position, true, targetType);
            }
            else
            {
                _avatarLookAt[sourceId] = new AvatarLookAtState(
                    targetId,
                    new Vector3((float)x, (float)y, (float)z),
                    false,
                    targetType);
            }

            _avatarLookAtFadeOuts.Remove(sourceId);
        }

        /// <summary>Drops an avatar's look-at target and starts the head fade-out if it was posing.</summary>
        private void RemoveAvatarLookAt(Guid avatarId)
        {
            lock (_avatarStateLock)
            {
                if (_avatarLookAt.Remove(avatarId))
                {
                    _avatarLookAtFadeOuts[avatarId] = Stopwatch.GetTimestamp();
                }
            }
        }

        /// <summary>
        /// Diagnostics: injects a LOOK_AT row locally without a simulator round trip, so an agent can
        /// verify the head motion offline (fixture crowd) or on a live avatar. Coordinates are an
        /// object-local offset when <paramref name="targetId"/> is set and region metres otherwise.
        /// A NONE/CLEAR type removes the state and starts the fade-out.
        /// </summary>
        public void InjectLookAt(Guid sourceAvatarId, Guid targetId, Vector3 offsetOrRegionPosition, byte targetType)
        {
            if (sourceAvatarId == Guid.Empty)
            {
                return;
            }

            lock (_avatarStateLock)
            {
                if (targetType is SimMessages.LookAtTargetNone or SimMessages.LookAtTargetClear)
                {
                    RemoveAvatarLookAt(sourceAvatarId);
                    return;
                }

                _avatarLookAt[sourceAvatarId] = new AvatarLookAtState(
                    targetId,
                    offsetOrRegionPosition,
                    targetId == Guid.Empty,
                    targetType);
                _avatarLookAtFadeOuts.Remove(sourceAvatarId);
            }
        }

        /// <summary>Diagnostics snapshot of every retained LOOK_AT row and whether it is posing a head.</summary>
        internal IReadOnlyList<WorldAvatarLookAtSnapshot> CaptureLookAtStates()
        {
            lock (_avatarStateLock)
            {
                var rows = new List<WorldAvatarLookAtSnapshot>(_avatarLookAt.Count);
                foreach (var pair in _avatarLookAt)
                {
                    rows.Add(new WorldAvatarLookAtSnapshot(
                        pair.Key,
                        pair.Value.TargetId,
                        pair.Value.TargetType,
                        pair.Value.TargetId != Guid.Empty,
                        _avatarHeadMotions.ContainsKey(pair.Key)));
                }

                return rows;
            }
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

            lock (_avatarStateLock)
            {
                _avatarPointAt.Remove(avatarId);
                _avatarPointAtBlends.Remove(avatarId);
                _avatarPointAtSolved.Remove(avatarId);
                _avatarPointAtFailure.Remove(avatarId);
                // Keep the look-at target (the effect still drives the rebuilt skeleton) but restart the
                // head smoothing from rest.
                _avatarHeadMotions.Remove(avatarId);
                _avatarLookAtFadeOuts.Remove(avatarId);

                // Drop the derived pose state so the next tick rebuilds the skeleton, joint overrides and
                // attachment frames from the appearance and the current motion set.
                _avatarJointOverrides.Remove(avatarId);
                _avatarJointOverrideSignatures.Remove(avatarId);
                lock (_avatarSampleLock)
                {
                    _avatarBlendedSamples.Remove(avatarId);
                }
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
            lock (_avatarStateLock)
            {
                UpdatePointAtCore(targetObjectId, localOffset, grab);
            }
        }

        private void UpdatePointAtCore(Guid targetObjectId, Vector3 localOffset, bool grab)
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

        /// <summary>
        /// Selection-driven look-at (LLAgentCamera::setLookAt with LOOKAT_TARGET_SELECT): the
        /// selected object becomes the avatar's local look target and the row is broadcast so nearby
        /// viewers see where the avatar looks. Mouselook owns the look-at while active (its higher
        /// priority row suppresses selection updates), and a cleared selection clears the row.
        /// </summary>
        public void UpdateSelectionLookAt(Guid targetObjectId, Vector3 localOffset)
        {
            lock (_avatarStateLock)
            {
                UpdateSelectionLookAtCore(targetObjectId, localOffset);
            }
        }

        private void UpdateSelectionLookAtCore(Guid targetObjectId, Vector3 localOffset)
        {
            if (_settings.WorldLookAtHints == false || IsMouselook)
            {
                return;
            }

            var selfId = _selfId;
            if (selfId == Guid.Empty)
            {
                return;
            }

            var client = Client;
            if (targetObjectId == Guid.Empty)
            {
                RemoveAvatarLookAt(selfId);
                if (client is not null)
                {
                    _ = SendLookAtClearAsync(client);
                }

                return;
            }

            InjectLookAt(selfId, targetObjectId, localOffset, SimMessages.LookAtTargetSelect);
            if (client is not null)
            {
                _ = SendLookAtAsync(client, ViewerEffectLookAtTarget.Select, targetObjectId, localOffset);
            }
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

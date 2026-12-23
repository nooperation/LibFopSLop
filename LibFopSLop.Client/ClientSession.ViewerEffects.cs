using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// One effect from the simulator's ViewerEffect stream. The position is region-local for the
    /// circuit that delivered it; GlobalPosition keeps the original double-precision grid metres.
    /// </summary>
    public sealed record ViewerEffectReceivedEvent(SimViewerEffect Effect, ulong RegionHandle, Vector3 RegionPosition) : ClientEvent;

    /// <summary>
    /// EPointAtType in llhudeffectpointat.h. <see cref="None"/> clears an active point-at; Select and
    /// Grab are the two states the official viewer broadcasts while an object is selected or dragged.
    /// </summary>
    public enum ViewerEffectPointAtTarget : byte
    {
        None = 0,
        Select = 1,
        Grab = 2,
    }

    /// <summary>
    /// ELookAtType in llhudeffectlookat.h. The type selects the attention priority and timeout;
    /// <see cref="None"/> clears the effect, and Mouselook/Select/Focus are the useful sender states.
    /// </summary>
    public enum ViewerEffectLookAtTarget : byte
    {
        None = 0,
        Idle = 1,
        AutoListen = 2,
        FreeLook = 3,
        Respond = 4,
        Hover = 5,
        Conversation = 6,
        Select = 7,
        Focus = 8,
        Mouselook = 9,
    }

    public sealed class ViewerEffectsClient
    {
        // LLHUDEffectPointAt's MAX_TIMEOUT and update thresholds (llhudeffectpointat.cpp): selection and
        // grab hits live until cleared, and position-only updates are throttled to 4 Hz and 5 cm.
        private const float PointAtDuration = float.MaxValue / 4f;
        private const float PointAtMoveThresholdSquared = 0.05f * 0.05f;
        private const double PointAtResendIntervalSeconds = 1.0 / 4.0;

        // LLHUDEffectLookAt's MAX_TIMEOUT and the same 4 Hz / 5 cm send gate
        // (llhudeffectlookat.cpp:57-60,394-466).
        private const float LookAtMaxTimeout = float.MaxValue / 2f;
        private const float LookAtMoveThresholdSquared = 0.05f * 0.05f;
        private const double LookAtResendIntervalSeconds = 1.0 / 4.0;

        private readonly SecondLifeClient _client;
        private readonly object _pointAtLock = new();
        private Guid _pointAtEffectId;
        private Guid _pointAtObjectId;
        private ViewerEffectPointAtTarget _pointAtTarget;
        private Vector3 _pointAtOffset;
        private long _pointAtLastSendTimestamp;
        // The newest point-at row has not gone out: no session could carry it (a region crossing or teleport was
        // under way). It is sent on region entry, or by the next call once the session is ready again.
        private bool _pointAtHeld;

        private readonly object _lookAtLock = new();
        private Guid _lookAtEffectId;
        private Guid _lookAtObjectId;
        private ViewerEffectLookAtTarget _lookAtTarget = ViewerEffectLookAtTarget.None;
        private Vector3 _lookAtPosition;
        private long _lookAtLastSendTimestamp;
        // LLHUDEffectLookAt::mKillTime: each accepted call pushes it to now + the type's timeout; 0 never expires.
        private long _lookAtKillTimestamp;
        // As _pointAtHeld, for the look-at row.
        private bool _lookAtHeld;

        internal ViewerEffectsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// The effect id of the session's point-at state, or <see cref="Guid.Empty"/> before the first
        /// send. Receivers key updates by this id (llhudeffectpointat.cpp), so it stays stable across
        /// target changes and clears until the client is recreated.
        /// </summary>
        public Guid PointAtEffectId
        {
            get
            {
                lock (_pointAtLock)
                {
                    return _pointAtEffectId;
                }
            }
        }

        /// <summary>
        /// Sends LL_HUD_EFFECT_POINT, the teleport-in/out spiral the official viewer broadcasts from
        /// process_teleport_finish and login (llviewermessage.cpp, llstartup.cpp). The simulator relays
        /// it to nearby viewers; the position is Second Life global metres.
        /// </summary>
        public Task SendPointAsync(Vector3 globalPosition, float duration = 0.5f, Vector4? color = null, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendViewerEffectAsync(
                SimMessages.ViewerEffectPoint,
                duration,
                color ?? Vector4.One,
                Guid.Empty,
                Guid.Empty,
                globalPosition,
                cancellationToken);
        }

        /// <summary>
        /// Sends one of the user-action spiral effects the official viewer broadcasts (LLHUDManager::createViewerEffect
        /// with send_to_sim): LL_HUD_EFFECT_SPHERE at a pick point (LLToolPie::showVisualContextMenuEffect, 0.25 s),
        /// LL_HUD_EFFECT_POINT at a position (delete, take), or LL_HUD_EFFECT_BEAM from a source object to a target
        /// object or position (give inventory, rez). <paramref name="effectId"/> lets the caller draw its own copy
        /// under the same id the simulator relays. Colour defaults to the White EffectColor.
        /// </summary>
        public Task SendSpiralAsync(
            byte type,
            Guid effectId,
            Guid sourceId,
            Guid targetId,
            Vector3 globalPosition,
            float duration,
            Vector4? color = null,
            CancellationToken cancellationToken = default)
        {
            if (type is not (SimMessages.ViewerEffectBeam or SimMessages.ViewerEffectPoint or SimMessages.ViewerEffectSphere or SimMessages.ViewerEffectSpiral))
            {
                throw new ArgumentOutOfRangeException(nameof(type), type, "Only BEAM, POINT, SPHERE and SPIRAL rows are spiral effects.");
            }

            ArgumentOutOfRangeException.ThrowIfEqual(effectId, Guid.Empty);
            return _client.GetConnectedSession().SendViewerEffectAsync(
                type,
                duration,
                color ?? ClientSession.EffectColor,
                sourceId,
                targetId,
                globalPosition,
                effectId,
                cancellationToken);
        }

        /// <summary>
        /// Sends LL_HUD_EFFECT_BEAM from one object to another, the spiral stream used when inventory is
        /// given or a texture is applied (llgiveinventory.cpp, llselectmgr.cpp).
        /// </summary>
        public Task SendBeamAsync(Guid sourceId, Guid targetId, float duration = 1f, Vector4? color = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sourceId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(targetId, Guid.Empty);
            return _client.GetConnectedSession().SendViewerEffectAsync(
                SimMessages.ViewerEffectBeam,
                duration,
                color ?? Vector4.One,
                sourceId,
                targetId,
                Vector3.Zero,
                cancellationToken);
        }

        /// <summary>
        /// Sends LL_HUD_EFFECT_POINTAT, the selection/grab hint the official viewer broadcasts
        /// (llselectmgr.cpp:7679, lltoolgrab.cpp:315). Nearby viewers show the avatar in the editing
        /// pose and point its arm at the target; the target position is an object-local offset.
        /// Repeated calls for the same target are throttled to the official 4 Hz / 5 cm rule, and the
        /// effect id is stable so receivers replace the target instead of stacking effects. While the session
        /// is between regions (a crossing or teleport) the newest row is held and sent on region entry, as the
        /// official viewer's effect goes to whichever region the agent has (LLHUDManager::sendEffects).
        /// </summary>
        public Task PointAtAsync(
            Guid targetObjectId,
            Vector3 localOffset,
            ViewerEffectPointAtTarget target = ViewerEffectPointAtTarget.Select,
            CancellationToken cancellationToken = default)
        {
            if (targetObjectId == Guid.Empty)
            {
                throw new ArgumentException("A point-at target object is required.", nameof(targetObjectId));
            }

            if (target is not (ViewerEffectPointAtTarget.Select or ViewerEffectPointAtTarget.Grab))
            {
                throw new ArgumentOutOfRangeException(nameof(target), "Use Select or Grab; call ClearPointAtAsync to clear.");
            }

            ClientSession? session;
            Guid effectId;
            lock (_pointAtLock)
            {
                var now = Stopwatch.GetTimestamp();
                var targetChanged = target != _pointAtTarget || targetObjectId != _pointAtObjectId;
                var moved = Vector3.DistanceSquared(localOffset, _pointAtOffset) > PointAtMoveThresholdSquared;
                var elapsed = _pointAtLastSendTimestamp == 0
                    ? double.PositiveInfinity
                    : Stopwatch.GetElapsedTime(_pointAtLastSendTimestamp, now).TotalSeconds;
                if (targetChanged == false && _pointAtHeld == false && (moved == false || elapsed < PointAtResendIntervalSeconds))
                {
                    return Task.CompletedTask;
                }

                if (_pointAtEffectId == Guid.Empty)
                {
                    _pointAtEffectId = Guid.NewGuid();
                }

                effectId = _pointAtEffectId;
                _pointAtTarget = target;
                _pointAtObjectId = targetObjectId;
                _pointAtOffset = localOffset;
                session = SendingSession();
                if (session is null)
                {
                    _pointAtHeld = true;
                    return Task.CompletedTask;
                }

                _pointAtHeld = false;
                _pointAtLastSendTimestamp = now;
            }

            return SendPointAtRow(session, effectId, (byte)target, targetObjectId, localOffset, PointAtDuration, cancellationToken);
        }

        /// <summary>
        /// Clears an active point-at with the official clear row: the same effect id, type NONE, a null
        /// target, the zero position and a zero duration (LLHUDEffectPointAt::setPointAt's CLEAR path).
        /// Idempotent — no packet is sent when nothing is active.
        /// </summary>
        public Task ClearPointAtAsync(CancellationToken cancellationToken = default)
        {
            ClientSession? session;
            Guid effectId;
            lock (_pointAtLock)
            {
                if (_pointAtTarget == ViewerEffectPointAtTarget.None || _pointAtEffectId == Guid.Empty)
                {
                    return Task.CompletedTask;
                }

                effectId = _pointAtEffectId;
                _pointAtTarget = ViewerEffectPointAtTarget.None;
                _pointAtObjectId = Guid.Empty;
                _pointAtOffset = Vector3.Zero;
                session = SendingSession();
                if (session is null)
                {
                    _pointAtHeld = true;
                    return Task.CompletedTask;
                }

                _pointAtHeld = false;
                _pointAtLastSendTimestamp = Stopwatch.GetTimestamp();
            }

            return SendPointAtRow(session, effectId, SimMessages.PointAtTargetNone, Guid.Empty, Vector3.Zero, 0f, cancellationToken);
        }

        /// <summary>
        /// The effect id of the session's look-at state, or <see cref="Guid.Empty"/> before the first
        /// send. Receivers key updates by this id (llhudeffectlookat.cpp), so it stays stable across
        /// target changes until the client is recreated.
        /// </summary>
        public Guid LookAtEffectId
        {
            get
            {
                lock (_lookAtLock)
                {
                    return _lookAtEffectId;
                }
            }
        }

        /// <summary>
        /// Sends LL_HUD_EFFECT_LOOKAT, the head/eye look direction the official viewer broadcasts
        /// from LLAgentCamera::setLookAt (llagentcamera.cpp:2896-2919). A non-empty target object
        /// makes <paramref name="positionOrOffset"/> an object-local offset; otherwise it is a
        /// region-space position (the client adds the region origin because the wire position is
        /// global). Lower-priority targets are ignored while a higher one is active, and repeated
        /// updates are gated to the official 4 Hz / 5 cm rule with a stable effect id.
        /// </summary>
        public Task LookAtAsync(
            ViewerEffectLookAtTarget target,
            Guid targetObjectId,
            Vector3 positionOrOffset,
            CancellationToken cancellationToken = default)
        {
            TryLookAt(target, targetObjectId, positionOrOffset, out var send, cancellationToken);
            return send;
        }

        /// <summary>The current look-at type (NONE when cleared or timed out and not yet replaced).</summary>
        public ViewerEffectLookAtTarget LookAtTarget
        {
            get
            {
                lock (_lookAtLock)
                {
                    return _lookAtTarget;
                }
            }
        }

        /// <summary>
        /// <see cref="LookAtAsync"/> that reports whether the target was accepted: false when a higher-priority target
        /// is still active (LLHUDEffectLookAt::setLookAt returns false). An accepted call extends the target's timeout even
        /// when the send gate holds the packet back; <paramref name="send"/> is a completed task then. Allocation-free
        /// when nothing is sent, so callers may run it every frame. It does not throw for the session's state: with
        /// the session between regions (or gone) the accepted target is held and sent on region entry.
        /// </summary>
        public bool TryLookAt(
            ViewerEffectLookAtTarget target,
            Guid targetObjectId,
            Vector3 positionOrOffset,
            out Task send,
            CancellationToken cancellationToken = default)
        {
            if (target == ViewerEffectLookAtTarget.None)
            {
                throw new ArgumentOutOfRangeException(nameof(target), "Use ClearLookAtAsync to clear.");
            }

            send = Task.CompletedTask;
            ClientSession? session;
            Guid effectId;
            lock (_lookAtLock)
            {
                var now = Stopwatch.GetTimestamp();
                if (_lookAtKillTimestamp != 0 && now > _lookAtKillTimestamp)
                {
                    // Timed out: the slot is free for any priority. The replacement row reuses the effect id, so
                    // receivers swap the target without a separate clear.
                    _lookAtTarget = ViewerEffectLookAtTarget.None;
                    _lookAtKillTimestamp = 0;
                }

                if (LookAtPriority(target) < LookAtPriority(_lookAtTarget))
                {
                    return false;
                }

                var duration = LookAtDuration(target);
                _lookAtKillTimestamp = duration >= LookAtMaxTimeout
                    ? 0
                    : now + (long)(duration * Stopwatch.Frequency);
                var targetChanged = target != _lookAtTarget || targetObjectId != _lookAtObjectId;
                var moved = Vector3.DistanceSquared(positionOrOffset, _lookAtPosition) > LookAtMoveThresholdSquared;
                var elapsed = _lookAtLastSendTimestamp == 0
                    ? double.PositiveInfinity
                    : Stopwatch.GetElapsedTime(_lookAtLastSendTimestamp, now).TotalSeconds;
                if (targetChanged == false && _lookAtHeld == false && (moved == false || elapsed < LookAtResendIntervalSeconds))
                {
                    return true;
                }

                if (_lookAtEffectId == Guid.Empty)
                {
                    _lookAtEffectId = Guid.NewGuid();
                }

                effectId = _lookAtEffectId;
                _lookAtTarget = target;
                _lookAtObjectId = targetObjectId;
                _lookAtPosition = positionOrOffset;
                session = SendingSession();
                if (session is null)
                {
                    _lookAtHeld = true;
                    return true;
                }

                _lookAtHeld = false;
                _lookAtLastSendTimestamp = now;
            }

            send = SendLookAtRow(session, effectId, (byte)target, targetObjectId, positionOrOffset, LookAtDuration(target), cancellationToken);
            return true;
        }

        /// <summary>
        /// LLHUDEffectLookAt::update's timeout: once an accepted target's timeout passes without a renewing call, the
        /// effect clears and the NONE row is sent ("look at timed out, so tell everyone"). Returns true when it expired
        /// now. Cheap enough to call every frame.
        /// </summary>
        public bool ExpireLookAt(out Task send, CancellationToken cancellationToken = default)
        {
            send = Task.CompletedTask;
            lock (_lookAtLock)
            {
                if (_lookAtKillTimestamp == 0
                    || _lookAtTarget == ViewerEffectLookAtTarget.None
                    || Stopwatch.GetTimestamp() <= _lookAtKillTimestamp)
                {
                    return false;
                }
            }

            send = ClearLookAtAsync(cancellationToken);
            return true;
        }

        /// <summary>
        /// Clears an active look-at with the official NONE row: same effect id, null target, zero
        /// position and duration (LLHUDEffectLookAt::clearLookAtTarget). Idempotent; held like a target while the
        /// session is between regions.
        /// </summary>
        public Task ClearLookAtAsync(CancellationToken cancellationToken = default)
        {
            ClientSession? session;
            Guid effectId;
            lock (_lookAtLock)
            {
                if (_lookAtTarget == ViewerEffectLookAtTarget.None || _lookAtEffectId == Guid.Empty)
                {
                    return Task.CompletedTask;
                }

                effectId = _lookAtEffectId;
                _lookAtTarget = ViewerEffectLookAtTarget.None;
                _lookAtObjectId = Guid.Empty;
                _lookAtPosition = Vector3.Zero;
                _lookAtKillTimestamp = 0;
                session = SendingSession();
                if (session is null)
                {
                    _lookAtHeld = true;
                    return Task.CompletedTask;
                }

                _lookAtHeld = false;
                _lookAtLastSendTimestamp = Stopwatch.GetTimestamp();
            }

            return SendLookAtRow(session, effectId, (byte)ViewerEffectLookAtTarget.None, Guid.Empty, Vector3.Zero, 0f, cancellationToken);
        }

        /// <summary>
        /// The session when it can carry an effect row now, else null: no session, one still connecting or closing, or
        /// one between regions. Read under the effect's lock: region entry sets the session ready before
        /// <see cref="SendHeldRows"/> takes that lock, so a row held here is always seen there.
        /// </summary>
        private ClientSession? SendingSession()
        {
            return _client.GetConnectedSessionOrNull() is { CanSendViewerEffects: true } session ? session : null;
        }

        /// <summary>
        /// Region entry (login, crossing, teleport): sends the rows that were held while no region could take them.
        /// Runs on the session loop; the sends only queue to its inbox.
        /// </summary>
        internal void SendHeldRows(ClientSession session)
        {
            var sendLookAt = false;
            Guid lookAtId;
            ViewerEffectLookAtTarget lookAtTarget;
            Guid lookAtObjectId;
            Vector3 lookAtPosition;
            lock (_lookAtLock)
            {
                lookAtId = _lookAtEffectId;
                lookAtTarget = _lookAtTarget;
                lookAtObjectId = _lookAtObjectId;
                lookAtPosition = _lookAtPosition;
                if (_lookAtHeld == true)
                {
                    _lookAtHeld = false;
                    _lookAtLastSendTimestamp = Stopwatch.GetTimestamp();
                    sendLookAt = lookAtId != Guid.Empty;
                }
            }

            if (sendLookAt == true)
            {
                var duration = lookAtTarget == ViewerEffectLookAtTarget.None ? 0f : LookAtDuration(lookAtTarget);
                ObserveHeldSend(SendLookAtRow(session, lookAtId, (byte)lookAtTarget, lookAtObjectId, lookAtPosition, duration, CancellationToken.None));
            }

            var sendPointAt = false;
            Guid pointAtId;
            ViewerEffectPointAtTarget pointAtTarget;
            Guid pointAtObjectId;
            Vector3 pointAtOffset;
            lock (_pointAtLock)
            {
                pointAtId = _pointAtEffectId;
                pointAtTarget = _pointAtTarget;
                pointAtObjectId = _pointAtObjectId;
                pointAtOffset = _pointAtOffset;
                if (_pointAtHeld == true)
                {
                    _pointAtHeld = false;
                    _pointAtLastSendTimestamp = Stopwatch.GetTimestamp();
                    sendPointAt = pointAtId != Guid.Empty;
                }
            }

            if (sendPointAt == true)
            {
                var duration = pointAtTarget == ViewerEffectPointAtTarget.None ? 0f : PointAtDuration;
                ObserveHeldSend(SendPointAtRow(session, pointAtId, (byte)pointAtTarget, pointAtObjectId, pointAtOffset, duration, CancellationToken.None));
            }
        }

        /// <summary>
        /// Queues a look-at row. The session can leave the ready state between <see cref="SendingSession"/> and here
        /// (another region change, a close); the row is held again then instead of the caller seeing an exception.
        /// </summary>
        private Task SendLookAtRow(ClientSession session, Guid effectId, byte targetType, Guid targetObjectId, Vector3 position, float duration, CancellationToken token)
        {
            try
            {
                return session.SendLookAtEffectAsync(effectId, targetType, targetObjectId, position, duration, token);
            }
            catch (InvalidOperationException)
            {
                lock (_lookAtLock)
                {
                    _lookAtHeld = true;
                }

                return Task.CompletedTask;
            }
        }

        /// <summary>As <see cref="SendLookAtRow"/>, for the point-at row.</summary>
        private Task SendPointAtRow(ClientSession session, Guid effectId, byte targetType, Guid targetObjectId, Vector3 offset, float duration, CancellationToken token)
        {
            try
            {
                return session.SendPointAtEffectAsync(effectId, targetType, targetObjectId, offset, duration, token);
            }
            catch (InvalidOperationException)
            {
                lock (_pointAtLock)
                {
                    _pointAtHeld = true;
                }

                return Task.CompletedTask;
            }
        }

        /// <summary>Nobody awaits a held row's send; a session that closed under it must not leave an unobserved fault.</summary>
        private static void ObserveHeldSend(Task send)
        {
            if (send.IsCompletedSuccessfully == false)
            {
                _ = send.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        /// <summary>Attention priorities from the official table (llhudeffectlookat.cpp:112-135).</summary>
        private static float LookAtPriority(ViewerEffectLookAtTarget target)
        {
            return target switch
            {
                ViewerEffectLookAtTarget.Idle => 1f,
                ViewerEffectLookAtTarget.FreeLook => 2f,
                ViewerEffectLookAtTarget.AutoListen or ViewerEffectLookAtTarget.Respond => 3f,
                ViewerEffectLookAtTarget.Hover => 4f,
                ViewerEffectLookAtTarget.Select or ViewerEffectLookAtTarget.Focus => 6f,
                ViewerEffectLookAtTarget.Mouselook => 7f,
                _ => 0f,
            };
        }

        /// <summary>Attention timeouts from the official table; long-lived states use MAX_TIMEOUT.</summary>
        private static float LookAtDuration(ViewerEffectLookAtTarget target)
        {
            return target switch
            {
                ViewerEffectLookAtTarget.Idle => 3f,
                ViewerEffectLookAtTarget.FreeLook => 2f,
                ViewerEffectLookAtTarget.Hover => 1f,
                ViewerEffectLookAtTarget.AutoListen or ViewerEffectLookAtTarget.Respond => 4f,
                _ => LookAtMaxTimeout,
            };
        }

        /// <summary>
        /// Sends LL_HUD_EFFECT_RESET_SKELETON, the avatar menu's "Reset Skeleton" (resetAnimations
        /// false) or "Reset Skeleton and Animations" (true) broadcast (llviewermenu.cpp;
        /// llhudeffectresetskeleton.cpp). Nearby viewers reset the target avatar's skeleton; with the
        /// flag the owner's animations stop and propagate through the simulator.
        /// </summary>
        public Task SendResetSkeletonAsync(
            Guid targetObjectId,
            bool resetAnimations,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(targetObjectId, Guid.Empty);
            return _client.GetConnectedSession().SendResetSkeletonEffectAsync(
                Guid.NewGuid(),
                targetObjectId,
                resetAnimations,
                cancellationToken);
        }
    }

    internal sealed partial class ClientSession
    {
        private const int MaximumViewerEffectRows = 64;
        private bool _teleportArrivalEffectPending;

        /// <summary>
        /// LLAgent's EffectColor: the constructor's cyan (llagent.cpp:452) is replaced at init by the skin's
        /// "EffectColor", which colors.xml maps to White (llagent.cpp:500, skins/default/colors.xml:361-362).
        /// </summary>
        internal static readonly Vector4 EffectColor = Vector4.One;

        /// <summary>LLHUDEffect's default duration (llhudeffect.cpp:42); the teleport and login spirals keep it.</summary>
        private const float DefaultEffectDuration = 1f;

        /// <summary>
        /// The arrival half of process_teleport_finish's "TeleportEnd" spiral: queued once the new
        /// region's AgentMovementComplete gives the agent its destination position, so the effect is
        /// broadcast through the new simulator to residents already there.
        /// </summary>
        private void QueueTeleportArrivalEffect(Vector3 regionPosition, ulong regionHandle)
        {
            QueuePointSpiralEffect(regionPosition, regionHandle, requireReady: false);
        }

        /// <summary>LLAgent's login spiral (llstartup.cpp:1916): broadcast once the first region is ready.</summary>
        private void QueueLoginEffect(Vector3 regionPosition, ulong regionHandle)
        {
            QueuePointSpiralEffect(regionPosition, regionHandle, requireReady: true);
        }

        /// <summary>
        /// The departure spiral at the origin region. Runs on the session loop while TeleportStart is handled, so
        /// it is written to the origin circuit immediately: queuing it through the inbox let a TeleportFinish that
        /// was already waiting promote first and send the spiral to the destination simulator instead.
        /// </summary>
        private void QueueTeleportDepartureEffect(ulong regionHandle)
        {
            if (_avatarPosition is not { } position || _login is not { } login || _ready == false || _closing == true)
            {
                return;
            }

            var originX = (double)(regionHandle >> 32);
            var originY = (double)(regionHandle & 0xFFFF_FFFF);
            var typeData = SimMessages.SpiralEffectData(
                Guid.Empty,
                Guid.Empty,
                originX + position.X,
                originY + position.Y,
                position.Z);
            var body = SimMessages.ViewerEffect(login.Agent, login.Session, Guid.NewGuid(), SimMessages.ViewerEffectPoint, DefaultEffectDuration, EffectColor, typeData);
            _circuit.Send(MessageId.ViewerEffect, body, reliable: true, zeroCode: true, Now);
            DrainOutput();
        }

        private void QueuePointSpiralEffect(Vector3 regionPosition, ulong regionHandle, bool requireReady)
        {
            var originX = (double)(regionHandle >> 32);
            var originY = (double)(regionHandle & 0xFFFF_FFFF);
            var globalPosition = new Vector3(
                (float)(originX + regionPosition.X),
                (float)(originY + regionPosition.Y),
                regionPosition.Z);
            _ = SendPointSpiralEffectAsync(globalPosition, requireReady);
        }

        private async Task SendPointSpiralEffectAsync(Vector3 globalPosition, bool requireReady)
        {
            try
            {
                await SendViewerEffectAsync(
                    SimMessages.ViewerEffectPoint,
                    DefaultEffectDuration,
                    EffectColor,
                    Guid.Empty,
                    Guid.Empty,
                    globalPosition,
                    _stopToken,
                    requireReady).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The teleport/login spiral is cosmetic; a closing or reconnecting circuit must not fault the session.
            }
        }

        internal Task SendViewerEffectAsync(
            byte type,
            float duration,
            Vector4 color,
            Guid sourceId,
            Guid targetId,
            Vector3 globalPosition,
            CancellationToken token,
            bool requireReady = true)
        {
            return SendViewerEffectAsync(type, duration, color, sourceId, targetId, globalPosition, Guid.NewGuid(), token, requireReady);
        }

        /// <summary>Sends one spiral-family row with a caller-chosen effect id (so a local copy and any echo match).</summary>
        internal Task SendViewerEffectAsync(
            byte type,
            float duration,
            Vector4 color,
            Guid sourceId,
            Guid targetId,
            Vector3 globalPosition,
            Guid effectId,
            CancellationToken token,
            bool requireReady = true)
        {
            var typeData = SimMessages.SpiralEffectData(sourceId, targetId, globalPosition.X, globalPosition.Y, globalPosition.Z);
            return SendViewerEffectCoreAsync(type, duration, color, effectId, typeData, token, requireReady);
        }

        /// <summary>
        /// Sends one LL_HUD_EFFECT_POINTAT row. The effect ID is stable for the lifetime of the
        /// session's point-at state so receivers replace the target instead of accumulating effects
        /// (LLHUDEffectPointAt::setPointAt); a clear is a NONE row with zero duration and a null target.
        /// </summary>
        internal Task SendPointAtEffectAsync(
            Guid effectId,
            byte targetType,
            Guid targetObjectId,
            Vector3 targetOffset,
            float duration,
            CancellationToken token,
            bool requireReady = true)
        {
            var login = _login ?? throw new InvalidOperationException("Sending a viewer effect requires a ready session.");
            var typeData = SimMessages.PointAtEffectData(
                login.Agent,
                targetObjectId,
                targetOffset.X,
                targetOffset.Y,
                targetOffset.Z,
                targetType);
            return SendViewerEffectCoreAsync(SimMessages.ViewerEffectPointAt, duration, Vector4.One, effectId, typeData, token, requireReady);
        }

        /// <summary>
        /// Sends one LL_HUD_EFFECT_LOOKAT row. A target object makes the position an object-local
        /// offset; a targetless row carries a global position, so a region-space position gains the
        /// region origin here (llhudeffectlookat.cpp:472-484, packData).
        /// </summary>
        internal Task SendLookAtEffectAsync(
            Guid effectId,
            byte targetType,
            Guid targetObjectId,
            Vector3 position,
            float duration,
            CancellationToken token,
            bool requireReady = true)
        {
            var login = _login ?? throw new InvalidOperationException("Sending a viewer effect requires a ready session.");
            var x = (double)position.X;
            var y = (double)position.Y;
            var z = (double)position.Z;
            if (targetObjectId == Guid.Empty)
            {
                x += (double)(login.RegionHandle >> 32);
                y += (double)(login.RegionHandle & 0xFFFF_FFFF);
            }

            var typeData = SimMessages.LookAtEffectData(login.Agent, targetObjectId, x, y, z, targetType);
            return SendViewerEffectCoreAsync(SimMessages.ViewerEffectLookAt, duration, Vector4.One, effectId, typeData, token, requireReady);
        }

        /// <summary>
        /// Sends one LL_HUD_EFFECT_RESET_SKELETON row, the avatar menu's skeleton reset. The 17-byte
        /// TypeData carries the target avatar and the reset-animations flag; the Effect AgentID is the
        /// source avatar (llhudeffectresetskeleton.cpp).
        /// </summary>
        internal Task SendResetSkeletonEffectAsync(
            Guid effectId,
            Guid targetObjectId,
            bool resetAnimations,
            CancellationToken token,
            bool requireReady = true)
        {
            if (targetObjectId == Guid.Empty)
            {
                throw new ArgumentException("A reset-skeleton target avatar is required.", nameof(targetObjectId));
            }

            var typeData = SimMessages.ResetSkeletonEffectData(targetObjectId, resetAnimations);
            return SendViewerEffectCoreAsync(
                SimMessages.ViewerEffectResetSkeleton,
                1f,
                Vector4.One,
                effectId,
                typeData,
                token,
                requireReady);
        }

        /// <summary>
        /// True while a ViewerEffect row can be sent: logged in, past region entry and not closing. False between a
        /// region handoff (CrossedRegion, TeleportFinish) and the destination's AgentMovementComplete.
        /// </summary>
        internal bool CanSendViewerEffects => _login is not null && _ready == true && _closing == false;

        /// <summary>
        /// Called on the session loop each time a region is entered (login, crossing, teleport), after the session is
        /// ready to send again.
        /// </summary>
        internal Action<ClientSession>? RegionReady { get; set; }

        private Task SendViewerEffectCoreAsync(
            byte type,
            float duration,
            Vector4 color,
            Guid effectId,
            byte[] typeData,
            CancellationToken token,
            bool requireReady)
        {
            if (float.IsFinite(duration) == false || duration < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be finite and non-negative.");
            }

            var login = _login ?? throw new InvalidOperationException("Sending a viewer effect requires a ready session.");
            if ((requireReady == true && _ready == false) || _closing == true)
            {
                throw new InvalidOperationException("Sending a viewer effect requires a ready session.");
            }

            var body = SimMessages.ViewerEffect(login.Agent, login.Session, effectId, type, duration, color, typeData);
            return SendRawAsync(MessageId.ViewerEffect, body, reliable: true, zeroCode: true, token);
        }

        private void ObserveViewerEffects(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadViewerEffects(packet.Body, MaximumViewerEffectRows, out var effects) == false)
            {
                return;
            }

            foreach (var effect in effects)
            {
                var regionPosition = effect.HasGlobalPosition
                    ? ToRegionPosition(effect.GlobalX, effect.GlobalY, effect.GlobalZ, regionHandle)
                    : Vector3.Zero;
                _events.TryWrite(new ViewerEffectReceivedEvent(effect, regionHandle, regionPosition));
            }
        }

        /// <summary>Region handles store the region's south-west corner in global metres.</summary>
        private static Vector3 ToRegionPosition(double globalX, double globalY, double globalZ, ulong regionHandle)
        {
            var originX = (double)(regionHandle >> 32);
            var originY = (double)(regionHandle & 0xFFFF_FFFF);
            return new Vector3((float)(globalX - originX), (float)(globalY - originY), (float)globalZ);
        }
    }
}

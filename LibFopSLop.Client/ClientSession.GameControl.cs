using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly GameControlScheduler _gameControl = new();

        internal GameControlSnapshot GameControlSnapshot => _gameControl.Snapshot(_simulatorFeatures?.GameControlEnabled == true);

        internal bool GameControlSendEnabled
        {
            get => _gameControl.SendEnabled;
            set => _gameControl.SendEnabled = value;
        }

        /// <summary>
        /// Records the current game-control state and sends it when due. Called from the caller's input thread; the
        /// session tick sends the backoff resends (100 ms, then x4 each time) the same way.
        /// </summary>
        internal void SubmitGameControl(GameControlMode mode, ReadOnlySpan<short> axes, uint buttons, ReadOnlySpan<short> modeAxes, uint modeButtons)
        {
            var now = Now;
            _gameControl.Update(mode, axes, buttons, modeAxes, modeButtons, now);
            PumpGameControl(now);
        }

        private void PumpGameControl(TimeSpan now)
        {
            // LLAppViewer::doFrame (llappviewer.cpp:5446-5453): only while the agent's region advertises
            // GameControlEnabled. While unsupported the deadline is left alone, so the first chance after the
            // feature appears sends at once.
            if (_closing || _login is not { } login || _simulatorFeatures?.GameControlEnabled != true)
            {
                return;
            }

            if (_gameControl.TryTakeDue(now, login.Agent, login.Session, out var body))
            {
                _ = SendRawAsync(MessageId.GameControlData, body, reliable: false, zeroCode: true, CancellationToken.None);
            }
        }
    }

    /// <summary>LLGameControl::AgentControlMode, the GameControlData ActionMode byte (message_template.msg:9349-9354).</summary>
    public enum GameControlMode : byte
    {
        Avatar = 0,
        Mouselook = 1,
        Flycam = 2,
        Captive = 3,
        Cursor = 4,
    }

    /// <summary>The last GameControlData sent and whether the current region accepts it.</summary>
    public readonly record struct GameControlSnapshot(
        bool RegionEnabled,
        bool SendEnabled,
        long Sent,
        byte NextPacket,
        GameControlMode Mode,
        short[] Axes,
        uint Buttons,
        short[] ModeAxes,
        uint ModeButtons,
        TimeSpan ResendPeriod);

    /// <summary>
    /// LLGameControl's send schedule (llgamecontrol.cpp:550-600, 3561-3568, 4060-4081): any change pulls the deadline in
    /// to now plus the minimum period (one simulator frame, at most 45 Hz; never later than an already pending deadline)
    /// and restarts the backoff;
    /// after each send the next resend waits 100 ms, then four times longer each time. Packet numbers wrap at 255.
    /// </summary>
    internal sealed class GameControlScheduler
    {
        public const int ModeAxisSlots = 7;
        internal static readonly TimeSpan FirstResendPeriod = TimeSpan.FromMilliseconds(100);
        private const float DefaultServerFrameRate = 45f;
        private const float MinimumServerFrameRate = 1f;
        internal static readonly TimeSpan MinimumSendPeriod = TimeSpan.FromTicks((long)(TimeSpan.TicksPerSecond / DefaultServerFrameRate));
        private const int ResendExpansionRate = 4;
        // Past this the backoff would overflow; the official keeps multiplying, but a day between idle resends is
        // already "never" for a live session.
        private static readonly TimeSpan MaximumResendPeriod = TimeSpan.FromDays(1);

        private readonly Lock _gate = new();
        private readonly short[] _axes = new short[SimMessages.GameControlCanonicalAxes];
        private readonly short[] _modeAxes = new short[ModeAxisSlots];
        private GameControlMode _mode;
        private uint _buttons;
        private uint _modeButtons;
        // Never sent: due at once (the official starts g_nextSend at 0, always in the past).
        private TimeSpan _nextSend = TimeSpan.MinValue;
        private TimeSpan _resendPeriod;
        private byte _packet;
        private long _sent;
        private volatile bool _sendEnabled = true;
        private TimeSpan _minimumSendPeriod = MinimumSendPeriod;

        /// <summary>The GameControlToServer preference (llgamecontrol.cpp:600, 3693).</summary>
        public bool SendEnabled
        {
            get => _sendEnabled;
            set => _sendEnabled = value;
        }

        /// <summary>
        /// LLGameControl::setServerFrameRate (llgamecontrol.cpp:3707-3715), fed from SimStats LL_SIM_STAT_FPS
        /// (llviewermessage.cpp:3954-3958): the send floor tracks the simulator, never faster than 45 Hz.
        /// </summary>
        public void SetServerFrameRate(float fps)
        {
            var rate = float.IsFinite(fps) && fps > 0 ? Math.Clamp(fps, MinimumServerFrameRate, DefaultServerFrameRate) : DefaultServerFrameRate;
            lock (_gate)
            {
                _minimumSendPeriod = TimeSpan.FromTicks((long)(TimeSpan.TicksPerSecond / rate));
            }
        }

        public void Update(GameControlMode mode, ReadOnlySpan<short> axes, uint buttons, ReadOnlySpan<short> modeAxes, uint modeButtons, TimeSpan now)
        {
            lock (_gate)
            {
                var changed = mode != _mode || buttons != _buttons || modeButtons != _modeButtons;
                changed |= CopyChanged(axes, _axes);
                changed |= CopyChanged(modeAxes, _modeAxes);
                _mode = mode;
                _buttons = buttons;
                _modeButtons = modeButtons;
                if (changed)
                {
                    _resendPeriod = TimeSpan.Zero;
                    var candidate = now + _minimumSendPeriod;
                    if (candidate < _nextSend)
                    {
                        _nextSend = candidate;
                    }
                }
            }
        }

        public bool TryTakeDue(TimeSpan now, Guid agent, Guid session, out byte[] body)
        {
            lock (_gate)
            {
                if (_sendEnabled == false || _nextSend >= now)
                {
                    body = [];
                    return false;
                }

                body = SimMessages.GameControlData(
                    agent,
                    session,
                    _packet++,
                    (byte)_mode,
                    _axes,
                    _buttons,
                    _modeAxes.AsSpan(0, ModeAxisCount(_mode)),
                    _modeButtons);
                _sent++;
                _resendPeriod = _resendPeriod == TimeSpan.Zero
                    ? (FirstResendPeriod > _minimumSendPeriod ? FirstResendPeriod : _minimumSendPeriod)
                    : (_resendPeriod * ResendExpansionRate > MaximumResendPeriod ? MaximumResendPeriod : _resendPeriod * ResendExpansionRate);
                _nextSend = now + (_resendPeriod > _minimumSendPeriod ? _resendPeriod : _minimumSendPeriod);
                return true;
            }
        }

        public GameControlSnapshot Snapshot(bool regionEnabled)
        {
            lock (_gate)
            {
                return new GameControlSnapshot(
                    regionEnabled,
                    _sendEnabled,
                    _sent,
                    _packet,
                    _mode,
                    (short[])_axes.Clone(),
                    _buttons,
                    _modeAxes.AsSpan(0, ModeAxisCount(_mode)).ToArray(),
                    _modeButtons,
                    _resendPeriod);
            }
        }

        /// <summary>LLGameControl::numSemanticAxesForMode (llgamecontrol.cpp:4084-4099).</summary>
        public static int ModeAxisCount(GameControlMode mode) => mode switch
        {
            GameControlMode.Avatar or GameControlMode.Mouselook or GameControlMode.Captive => 5,
            GameControlMode.Cursor => 6,
            GameControlMode.Flycam => 7,
            _ => 0,
        };

        private static bool CopyChanged(ReadOnlySpan<short> source, short[] target)
        {
            var changed = false;
            for (var i = 0; i < target.Length; i++)
            {
                var value = i < source.Length ? source[i] : (short)0;
                if (target[i] != value)
                {
                    target[i] = value;
                    changed = true;
                }
            }

            return changed;
        }
    }
}

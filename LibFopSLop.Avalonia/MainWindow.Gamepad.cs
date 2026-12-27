using System.Numerics;
using Avalonia;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>
/// Gamepad avatar control (JS1, LLGameControl avatar mode). An XInput controller is polled at 60 Hz while connected (every
/// 500 ms otherwise, with slot scans every 2 s); its translated controls join the keyboard's movement holds, running follows
/// the analog run hysteresis, holding Jump for 0.5 s takes off (AutomaticFly), and West/Start/right stick toggle sit,
/// mouselook and flycam. As in the official viewer it acts only while the window has focus, here also only on the World tab.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan GamepadActiveInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan GamepadIdleInterval = TimeSpan.FromMilliseconds(500);
    private const MovementControls GamepadMovementMask =
        MovementControls.Forward | MovementControls.Backward | MovementControls.StrafeLeft | MovementControls.StrafeRight;

    private readonly XInputGamepad _gamepad = new();
    private readonly GamepadTranslator _gamepadTranslator = new();
    private DispatcherTimer? _gamepadTimer;
    private MovementControls _gamepadHeld;
    private long _gamepadUpSince;
    private bool _gamepadAutoFlew;
    private bool? _gamepadRunRequested;
    private GamepadSample _injectedGamepad;
    private long _injectedGamepadUntil;
    private GamepadCommands _gamepadLastCommands;
    private float _gamepadYawRate = 1f;
    private float _gamepadPitchRate = 1f;
    private bool _gamepadCursorMode;
    private GamepadMode _gamepadMode;
    private GamepadMouseButtons _gamepadMouseButtons;
    private long _gamepadLastPoll;
    private Vector2 _gamepadCursorRemainder;
    private GamepadSample _gameControlPad;
    private GameControlSettings? _gamepadBindingsSource;
    private object? _gameControlSendClient;

    /// <summary>Diagnostics: the controls the gamepad currently holds and whether a controller is connected.</summary>
    internal object GamepadDiagnostics => new
    {
        connected = _gamepad.Connected,
        slot = _gamepad.Slot,
        injected = Environment.TickCount64 < _injectedGamepadUntil,
        held = _gamepadHeld.ToString(),
        runRequested = _gamepadRunRequested,
        lastCommands = _gamepadLastCommands.ToString(),
        yawRate = _gamepadYawRate,
        pitchRate = _gamepadPitchRate,
        mode = _gamepadMode.ToString(),
        cursorMode = _gamepadCursorMode,
        mouseButtons = _gamepadMouseButtons.ToString(),
        flycam = _flycamMode,
        mouselook = _viewModel?.IsMouselook,
        zoom = _gamepadLastZoom,
        scroll = _gamepadLastScroll,
        bindings = GamepadBindingDiagnostics(),
        gameControl = GameControlDiagnostics(),
    };

    private float _gamepadLastZoom;
    private float _gamepadLastScroll;

    /// <summary>Diagnostics: the compiled bindings of every mode (canonical input to action) and the device options.</summary>
    private object GamepadBindingDiagnostics()
    {
        var bindings = CurrentGamepadBindings();
        var modes = new Dictionary<string, object>(GamepadBindings.ModeNames.Length);
        for (var mode = 0; mode < GamepadBindings.ModeNames.Length; mode++)
        {
            var table = bindings.Table((GamepadMode)mode);
            var axes = new Dictionary<string, string>();
            for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
            {
                var binding = table.AxisBinding(axis);
                if (binding.Action != GamepadAxisAction.None)
                {
                    axes[GamepadBindings.AxisInputNames[axis]] = GamepadBindings.Label(binding.Action) + (binding.Invert ? " (inverted)" : string.Empty);
                }
            }

            var buttons = new Dictionary<string, string>();
            for (var button = 0; button < GamepadBindings.ButtonCount; button++)
            {
                if (table.ButtonAction(button) is var action and not GamepadButtonAction.None)
                {
                    buttons[GamepadBindings.ButtonInputNames[button]] = GamepadBindings.Label(action);
                }
            }

            modes[GamepadBindings.ModeNames[mode]] = new { enabled = table.Enabled, speedFactor = table.SpeedFactor, axes, buttons };
        }

        var deadZones = new short[GamepadBindings.AxisCount];
        var inverted = new bool[GamepadBindings.AxisCount];
        for (var axis = 0; axis < GamepadBindings.AxisCount; axis++)
        {
            deadZones[axis] = bindings.DeadZone(axis);
            inverted[axis] = bindings.AxisInverted(axis);
        }

        return new { bindings.SendToServer, bindings.AllowFlycamRoll, bindings.FlycamCrosshair, bindings.FlycamHideCursor, deadZones, inverted, modes };
    }

    /// <summary>
    /// The bindings compiled from the saved Game Control preferences; recompiled only when Preferences replaces the
    /// settings object, so the 60 Hz poll pays one reference compare.
    /// </summary>
    private GamepadBindings CurrentGamepadBindings()
    {
        var source = _viewModel?.Settings.GameControl;
        if (ReferenceEquals(source, _gamepadBindingsSource) == false)
        {
            _gamepadBindingsSource = source;
            _gamepadTranslator.Bindings = new GamepadBindings(source);
            _gameControlSendClient = null;
            if (WorldViewport.Camera is { } camera)
            {
                camera.FlycamSpeedFactor = _gamepadTranslator.Bindings.Table(GamepadMode.Flycam).SpeedFactor;
                camera.FlycamAllowRoll = _gamepadTranslator.Bindings.AllowFlycamRoll;
            }

            FlycamCrosshair.IsVisible = _flycamMode && _gamepadTranslator.Bindings.FlycamCrosshair;
            WorldViewport.FlycamHideCursor = _gamepadTranslator.Bindings.FlycamHideCursor;
        }

        return _gamepadTranslator.Bindings;
    }

    internal object? GameControlDiagnostics()
    {
        try
        {
            if (_viewModel?.Client is not { } client)
            {
                return null;
            }

            var snapshot = client.GameControl.Snapshot;
            return new
            {
                regionEnabled = snapshot.RegionEnabled,
                sendEnabled = snapshot.SendEnabled,
                sent = snapshot.Sent,
                nextPacket = snapshot.NextPacket,
                mode = snapshot.Mode.ToString(),
                axes = snapshot.Axes,
                buttons = snapshot.Buttons,
                modeAxes = snapshot.ModeAxes,
                modeButtons = snapshot.ModeButtons,
                resendMs = snapshot.ResendPeriod.TotalMilliseconds,
            };
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// GameControlData for scripts with PERMISSION_USE_GAME_CONTROLS (JS4, llappviewer.cpp:5440-5453). Submitted on every
    /// gamepad poll and keyboard edge; the library compares, paces and resends, and sends only where the region advertises
    /// GameControlEnabled. Without focus the controller contributes nothing (LLGameControl::processEvents clearAllStates).
    /// </summary>
    private void SubmitGameControl()
    {
        if (_viewModel is not { IsConnected: true, Client: { } client } viewModel)
        {
            return;
        }

        var bindings = CurrentGamepadBindings();
        var mode = GameControlStateBuilder.Mode(_gamepadCursorMode, _flycamMode, viewModel.IsMouselook, viewModel.IsSeated);
        var cursor = mode == GameControlMode.Cursor ? ReadGameControlCursor() : default;
        Span<short> axes = stackalloc short[6];
        Span<short> modeAxes = stackalloc short[7];
        GameControlStateBuilder.Build(_gameControlPad, mode, KeyboardHeldControls(), viewModel.IsRunning, cursor, axes, out var buttons, modeAxes, out var modeButtons, bindings);
        try
        {
            // "Send game control data to server" (game_control_to_server); applied once per session or preference change.
            if (ReferenceEquals(_gameControlSendClient, client) == false)
            {
                client.GameControl.SendEnabled = bindings.SendToServer;
                _gameControlSendClient = client;
            }

            client.GameControl.Submit(mode, axes, buttons, modeAxes, modeButtons);
        }
        catch (InvalidOperationException)
        {
            // Session ending; the next login starts a fresh schedule.
        }
    }

    /// <summary>The pointer inside the client area in DIPs (top-left origin) and the real mouse buttons.</summary>
    private GameControlCursor ReadGameControlCursor()
    {
        var width = (int)ClientSize.Width;
        var height = (int)ClientSize.Height;
        if (MouselookPointer.TryGetCursorPosition(out var screen) == false)
        {
            return new GameControlCursor(0, 0, width, height, false, false);
        }

        var isInFront = ForegroundWindow.Is(this);
        var origin = this.PointToScreen(default);
        var scale = RenderScaling <= 0 ? 1 : RenderScaling;
        return new GameControlCursor(
            (int)((screen.X - origin.X) / scale),
            (int)((screen.Y - origin.Y) / scale),
            width,
            height,
            isInFront && MouselookPointer.IsButtonDown(right: false),
            isInFront && MouselookPointer.IsButtonDown(right: true));
    }

    /// <summary>Diagnostics: feeds a synthetic sample through the same path as a real controller for <paramref name="duration"/>.</summary>
    internal void InjectGamepad(GamepadSample sample, TimeSpan duration)
    {
        _injectedGamepad = sample;
        _injectedGamepadUntil = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        StartGamepadPolling();
        if (_gamepadTimer is not null)
        {
            _gamepadTimer.Interval = GamepadActiveInterval;
        }

        PollGamepad();
    }

    private void StartGamepadPolling()
    {
        if (_gamepadTimer is not null)
        {
            return;
        }

        _gamepadTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = GamepadIdleInterval };
        _gamepadTimer.Tick += (_, _) => PollGamepad();
        _gamepadTimer.Start();
    }

    private void PollGamepad()
    {
        var now = Environment.TickCount64;
        var injected = now < _injectedGamepadUntil;
        GamepadSample sample;
        bool have;
        if (injected)
        {
            sample = _injectedGamepad;
            have = true;
        }
        else
        {
            have = _gamepad.TryRead(out sample);
        }

        if (_gamepadTimer is not null)
        {
            var interval = have ? GamepadActiveInterval : GamepadIdleInterval;
            if (_gamepadTimer.Interval != interval)
            {
                _gamepadTimer.Interval = interval;
            }
        }

        var active = have
            && (injected || ForegroundWindow.Is(this))
            && ReferenceEquals(CenterTabs.SelectedItem, WorldTab)
            && _viewModel is { IsConnected: true };
        if (active == false)
        {
            ReleaseGamepad();
            return;
        }

        // LLAgent::updateGameControlMode: cursor, then flycam, then mouselook, then seated (captive), then avatar.
        var bindings = CurrentGamepadBindings();
        var mode = _gamepadCursorMode ? GamepadMode.Cursor
            : _flycamMode ? GamepadMode.Flycam
            : _viewModel!.IsMouselook ? GamepadMode.Mouselook
            : _viewModel.IsSeated ? GamepadMode.Captive
            : GamepadMode.Avatar;
        _gamepadMode = mode;
        _gameControlPad = sample;
        var actions = _gamepadTranslator.Translate(sample, mode, _flycamMode);
        var dt = _gamepadLastPoll == 0 ? 0f : MathF.Min((now - _gamepadLastPoll) / 1000f, 0.2f);
        _gamepadLastPoll = now;
        _gamepadLastCommands = actions.Commands == GamepadCommands.None ? _gamepadLastCommands : actions.Commands;
        if (actions.Commands != GamepadCommands.None || actions.Flycam != default || actions.YawAmplitude != 0 || actions.PitchAmplitude != 0)
        {
            IdleClock.Touch();
        }

        if ((actions.Commands & GamepadCommands.ToggleCursor) != 0)
        {
            _gamepadCursorMode = !_gamepadCursorMode;
            if (_gamepadCursorMode && _viewModel!.IsMouselook)
            {
                // Our mouselook recentres the hidden cursor every move, so a stick-driven pointer cannot coexist with it.
                ExitMouselook();
            }
        }

        if ((actions.Commands & GamepadCommands.ToggleFlycam) != 0)
        {
            ToggleFlycam();
        }

        if ((actions.Commands & GamepadCommands.ToggleMouselook) != 0)
        {
            ToggleMouselook();
        }

        if ((actions.Commands & GamepadCommands.ToggleSpeak) != 0)
        {
            _viewModel!.ToggleVoicePtt();
        }

        if ((actions.Commands & GamepadCommands.ToggleSit) != 0 && _viewModel!.SitStandCommand.CanExecute(null))
        {
            _viewModel.SitStandCommand.Execute(null);
        }

        if ((actions.Commands & GamepadCommands.Escape) != 0)
        {
            ResetGamepadToAvatarMode();
        }

        if ((actions.Commands & GamepadCommands.Unroll) != 0)
        {
            WorldViewport.Camera?.StartUnroll();
        }

        ApplyGamepadCameraZoom(actions.Zoom, actions.Scroll, dt);

        if (mode == GamepadMode.Cursor)
        {
            MoveGamepadCursor(actions.CursorX, actions.CursorY, dt);
        }

        ApplyGamepadMouseButtons(actions.MouseButtons);

        // Flycam drives the free camera only; avatar controls stay released (LLAgent::applyExternalActions returns early).
        // Cursor over an engaged flycam merges the flycam mappings underneath, so the same actions carry its channels.
        WorldViewport.SetFlycamAxes(_flycamMode && mode is GamepadMode.Flycam or GamepadMode.Cursor ? actions.Flycam : default);
        var controls = _flycamMode ? MovementControls.None : actions.Controls;
        var keyboard = KeyboardHeldControls();
        // Turn/look speed follows the stick deflection (LLAgent::applyExternalActions moveYaw(|mYawAmplitude|)), scaled by
        // the Slow..Fast slider: mouselook's for turn and look, avatar's for turn only (llagent.cpp:5310-5322). A held key
        // wins with the full rate, as the keyboard's moveYaw(1) does.
        const MovementControls turn = MovementControls.TurnLeft | MovementControls.TurnRight;
        const MovementControls look = MovementControls.LookUp | MovementControls.LookDown;
        var speed = bindings.Table(mode).SpeedFactor;
        var turnFactor = mode is GamepadMode.Avatar or GamepadMode.Mouselook ? speed : 1f;
        var lookFactor = mode == GamepadMode.Mouselook ? speed : 1f;
        SetGamepadTurnRates(
            (controls & turn) != 0 && (keyboard & turn) == 0 ? Math.Abs(actions.YawAmplitude) * turnFactor : 1f,
            (controls & look) != 0 && (keyboard & look) == 0 ? Math.Abs(actions.PitchAmplitude) * lookFactor : 1f);
        ApplyGamepadControls(controls, keyboard, actions.Running, now);
        SubmitGameControl();
    }

    /// <summary>LLAgent::resetToAvatarMode (llagent.cpp:5438): ESC leaves cursor mode, flycam and mouselook.</summary>
    private void ResetGamepadToAvatarMode()
    {
        _gamepadCursorMode = false;
        if (_flycamMode)
        {
            ExitFlycam();
        }

        if (_viewModel?.IsMouselook == true)
        {
            ExitMouselook();
        }
    }

    /// <summary>
    /// "Zoom +/-" scales the field of view by 1.2^-amplitude per second (FOV_ZOOM_RATE) and "Scroll +/-" moves the camera
    /// like 8 wheel clicks per second at full deflection (llagent.cpp:5340-5361). Both are unbound by default.
    /// </summary>
    private void ApplyGamepadCameraZoom(float zoom, float scroll, float dt)
    {
        _gamepadLastZoom = zoom;
        _gamepadLastScroll = scroll;
        if (dt <= 0 || (zoom == 0 && scroll == 0) || WorldViewport.Camera is not { } camera)
        {
            return;
        }

        if (zoom != 0)
        {
            camera.ZoomFieldOfView(MathF.Pow(1.2f, -zoom * dt));
        }

        if (scroll != 0 && _flycamMode == false && _viewModel?.IsMouselook != true)
        {
            camera.WheelZoom(scroll * 8f * dt);
        }

        WorldViewport.RequestNextFrameRendering();
    }

    /// <summary>Cursor mode: the stick moves the pointer at 1200 px/s at full deflection, kept inside the window.</summary>
    private void MoveGamepadCursor(float x, float y, float dt)
    {
        if ((x == 0 && y == 0) || dt <= 0 || ForegroundWindow.Is(this) == false || MouselookPointer.TryGetCursorPosition(out var cursor) == false)
        {
            return;
        }

        const float PixelsPerSecond = 1200f;
        var scale = RenderScaling;
        var origin = this.PointToScreen(default);
        var width = (int)(ClientSize.Width * scale);
        var height = (int)(ClientSize.Height * scale);
        _gamepadCursorRemainder += new Vector2(x, y) * (PixelsPerSecond * (float)scale * dt);
        var stepX = (int)_gamepadCursorRemainder.X;
        var stepY = (int)_gamepadCursorRemainder.Y;
        _gamepadCursorRemainder -= new Vector2(stepX, stepY);
        var target = new MouselookPointer.ScreenPoint(
            Math.Clamp(cursor.X + stepX, origin.X, origin.X + Math.Max(0, width - 1)),
            Math.Clamp(cursor.Y + stepY, origin.Y, origin.Y + Math.Max(0, height - 1)));
        if (target != cursor)
        {
            MouselookPointer.Warp(target);
        }
    }

    /// <summary>
    /// Simulated mouse buttons are level-triggered; press/release edges go out as real clicks at the cursor, so tools,
    /// picking and menus see them like hardware (LLAgent::applyExternalActions). Presses need this window in the foreground
    /// (injected samples included, since the click lands on whatever is under the cursor); releases always go out so no
    /// button is left stuck.
    /// </summary>
    private void ApplyGamepadMouseButtons(GamepadMouseButtons buttons)
    {
        if (ForegroundWindow.Is(this) == false)
        {
            buttons = GamepadMouseButtons.None;
        }

        var pressed = buttons & ~_gamepadMouseButtons;
        var released = _gamepadMouseButtons & ~buttons;
        _gamepadMouseButtons = buttons;
        if ((pressed & GamepadMouseButtons.Left) != 0)
        {
            MouselookPointer.SendButton(right: false, down: true);
        }

        if ((released & GamepadMouseButtons.Left) != 0)
        {
            MouselookPointer.SendButton(right: false, down: false);
        }

        if ((pressed & GamepadMouseButtons.Right) != 0)
        {
            MouselookPointer.SendButton(right: true, down: true);
        }

        if ((released & GamepadMouseButtons.Right) != 0)
        {
            MouselookPointer.SendButton(right: true, down: false);
        }
    }

    private void SetGamepadTurnRates(float yaw, float pitch)
    {
        // Quantized so a resting thumb's jitter does not rewrite the rate every poll.
        yaw = MathF.Round(yaw, 2);
        pitch = MathF.Round(pitch, 2);
        if (yaw == _gamepadYawRate && pitch == _gamepadPitchRate)
        {
            return;
        }

        try
        {
            _viewModel?.Client?.Movement.SetTurnRates(yaw, pitch);
            _gamepadYawRate = yaw;
            _gamepadPitchRate = pitch;
        }
        catch (InvalidOperationException)
        {
            // Not connected yet; the next poll retries.
        }
    }

    private void ApplyGamepadControls(MovementControls target, MovementControls keyboard, bool running, long now)
    {
        var viewModel = _viewModel!;
        if (target != MovementControls.None)
        {
            IdleClock.Touch();
        }

        var released = _gamepadHeld & ~target & ~keyboard;
        var pressed = target & ~_gamepadHeld & ~keyboard;
        _gamepadHeld = target;
        if (released != MovementControls.None)
        {
            viewModel.EndMovementHold(released);
        }

        if ((pressed & MovementControls.Up) != 0)
        {
            viewModel.BeginJumpHold();
            pressed &= ~MovementControls.Up;
        }

        if (pressed != MovementControls.None)
        {
            viewModel.BeginMovementHold(pressed);
        }

        // Held Up while walking takes off after 0.5 s (LLAgent::applyExternalActions FLY_TIME with AutomaticFly).
        if ((target & MovementControls.Up) != 0 && viewModel.IsFlying == false)
        {
            if (_gamepadUpSince == 0)
            {
                _gamepadUpSince = now;
            }
            else if (viewModel.JumpTakesOff && _gamepadAutoFlew == false && now - _gamepadUpSince > 500 && viewModel.FlyCommand.CanExecute(null))
            {
                _gamepadAutoFlew = true;
                viewModel.FlyCommand.Execute(null);
                DiagnosticsHub.Record("input", "Held gamepad jump engaged automatic fly.", new { });
            }
        }
        else
        {
            _gamepadUpSince = 0;
            _gamepadAutoFlew = false;
        }

        // Analog running applies only while a ground-movement control is held, as in the official.
        if ((target & GamepadMovementMask) != 0 && running != viewModel.IsRunning && _gamepadRunRequested != running)
        {
            _gamepadRunRequested = running;
            _ = viewModel.SetRunningAsync(running, temporary: true);
        }
        else if (running == viewModel.IsRunning)
        {
            _gamepadRunRequested = null;
        }
    }

    private MovementControls KeyboardHeldControls()
    {
        var held = MovementControls.None;
        foreach (var controls in _worldMovementKeys.Values)
        {
            held |= controls;
        }

        if (_jumpHeld)
        {
            held |= MovementControls.Up;
        }

        if (_downHeld)
        {
            held |= MovementControls.Down;
        }

        return held;
    }

    private void ReleaseGamepad()
    {
        if (_gamepadHeld != MovementControls.None && _viewModel is not null)
        {
            var release = _gamepadHeld & ~KeyboardHeldControls();
            if (release != MovementControls.None)
            {
                _viewModel.EndMovementHold(release);
            }
        }

        _gamepadHeld = MovementControls.None;
        _gamepadUpSince = 0;
        _gamepadAutoFlew = false;
        _gamepadRunRequested = null;
        _gamepadTranslator.Reset();
        _gamepadLastPoll = 0;
        _gamepadCursorRemainder = default;
        ApplyGamepadMouseButtons(GamepadMouseButtons.None);
        WorldViewport.SetFlycamAxes(default);
        SetGamepadTurnRates(1f, 1f);
        _gameControlPad = default;
        SubmitGameControl();
    }
}

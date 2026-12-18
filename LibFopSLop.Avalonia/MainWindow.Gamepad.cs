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
        gameControl = GameControlDiagnostics(),
    };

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

        var mode = GameControlStateBuilder.Mode(_gamepadCursorMode, _flycamMode, viewModel.IsMouselook, viewModel.IsSeated);
        var cursor = mode == GameControlMode.Cursor ? ReadGameControlCursor() : default;
        Span<short> axes = stackalloc short[6];
        Span<short> modeAxes = stackalloc short[7];
        GameControlStateBuilder.Build(_gameControlPad, mode, KeyboardHeldControls(), viewModel.IsRunning, cursor, axes, out var buttons, modeAxes, out var modeButtons);
        try
        {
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

        var origin = this.PointToScreen(default);
        var scale = RenderScaling <= 0 ? 1 : RenderScaling;
        return new GameControlCursor(
            (int)((screen.X - origin.X) / scale),
            (int)((screen.Y - origin.Y) / scale),
            width,
            height,
            IsActive && MouselookPointer.IsButtonDown(right: false),
            IsActive && MouselookPointer.IsButtonDown(right: true));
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
            && (injected || IsActive)
            && ReferenceEquals(CenterTabs.SelectedItem, WorldTab)
            && _viewModel is { IsConnected: true };
        if (active == false)
        {
            ReleaseGamepad();
            return;
        }

        // LLAgent::updateGameControlMode: cursor, then flycam, then mouselook; seated (captive) uses the avatar bindings.
        var mode = _gamepadCursorMode ? GamepadMode.Cursor
            : _flycamMode ? GamepadMode.Flycam
            : _viewModel!.IsMouselook ? GamepadMode.Mouselook
            : GamepadMode.Avatar;
        _gamepadMode = mode;
        _gameControlPad = sample;
        var actions = _gamepadTranslator.Translate(sample, mode);
        var dt = _gamepadLastPoll == 0 ? 0f : MathF.Min((now - _gamepadLastPoll) / 1000f, 0.2f);
        _gamepadLastPoll = now;
        _gamepadLastCommands = actions.Commands == GamepadCommands.None ? _gamepadLastCommands : actions.Commands;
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

        if ((actions.Commands & GamepadCommands.ToggleSit) != 0 && _viewModel!.SitStandCommand.CanExecute(null))
        {
            _viewModel.SitStandCommand.Execute(null);
        }

        if (mode == GamepadMode.Cursor)
        {
            MoveGamepadCursor(actions.CursorX, actions.CursorY, dt);
        }

        ApplyGamepadMouseButtons(actions.MouseButtons);

        // Flycam drives the free camera only; avatar controls stay released (LLAgent::applyExternalActions returns early).
        WorldViewport.SetFlycamAxes(mode == GamepadMode.Flycam ? actions.Flycam
            : mode == GamepadMode.Cursor && _flycamMode ? GamepadTranslator.FlycamAxes(sample, leftStick: false)
            : default);
        var controls = _flycamMode ? MovementControls.None : actions.Controls;
        var keyboard = KeyboardHeldControls();
        // Turn/look speed follows the stick deflection (LLAgent::applyExternalActions moveYaw(|mYawAmplitude|), avatar
        // speed factor 1.0); a held key wins with the full rate, as the keyboard's moveYaw(1) does.
        const MovementControls turn = MovementControls.TurnLeft | MovementControls.TurnRight;
        const MovementControls look = MovementControls.LookUp | MovementControls.LookDown;
        SetGamepadTurnRates(
            (controls & turn) != 0 && (keyboard & turn) == 0 ? Math.Abs(actions.YawAmplitude) : 1f,
            (controls & look) != 0 && (keyboard & look) == 0 ? Math.Abs(actions.PitchAmplitude) : 1f);
        ApplyGamepadControls(controls, keyboard, actions.Running, now);
        SubmitGameControl();
    }

    /// <summary>Cursor mode: the stick moves the pointer at 1200 px/s at full deflection, kept inside the window.</summary>
    private void MoveGamepadCursor(float x, float y, float dt)
    {
        if ((x == 0 && y == 0) || dt <= 0 || IsActive == false || MouselookPointer.TryGetCursorPosition(out var cursor) == false)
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
        if (IsActive == false)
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
            else if (_gamepadAutoFlew == false && now - _gamepadUpSince > 500 && viewModel.FlyCommand.CanExecute(null))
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
            _ = viewModel.SetRunningAsync(running);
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

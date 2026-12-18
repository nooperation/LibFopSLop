using Avalonia.Threading;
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

    /// <summary>Diagnostics: the controls the gamepad currently holds and whether a controller is connected.</summary>
    internal object GamepadDiagnostics => new
    {
        connected = _gamepad.Connected,
        slot = _gamepad.Slot,
        injected = Environment.TickCount64 < _injectedGamepadUntil,
        held = _gamepadHeld.ToString(),
        runRequested = _gamepadRunRequested,
        lastCommands = _gamepadLastCommands.ToString(),
        flycam = _flycamMode,
        mouselook = _viewModel?.IsMouselook,
    };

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

        var actions = _gamepadTranslator.Translate(sample);
        _gamepadLastCommands = actions.Commands == GamepadCommands.None ? _gamepadLastCommands : actions.Commands;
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

        // Flycam mode has its own action set (truck/dolly/pan/tilt/boom), not ported yet: avatar controls stay released.
        ApplyGamepadControls(_flycamMode ? MovementControls.None : actions.Controls, actions.Running, now);
    }

    private void ApplyGamepadControls(MovementControls target, bool running, long now)
    {
        var viewModel = _viewModel!;
        var keyboard = KeyboardHeldControls();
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
    }
}

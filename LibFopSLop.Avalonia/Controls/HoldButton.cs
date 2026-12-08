using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>A movement button that holds the control until pointer/key release.</summary>
    public sealed class HoldButton : Button
    {
        private bool _pointerHeld;
        private bool _keyHeld;
        private bool _suppressClick;
        private DispatcherTimer? _syntheticHoldTimer;

        public HoldButton()
        {
            Click += OnHoldButtonClick;
        }

        public MovementControls Movement { get; set; }

        public event EventHandler? HoldStarted;
        public event EventHandler? HoldEnded;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (_pointerHeld == false && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _pointerHeld = true;
                _suppressClick = true;
                BeginHold();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_pointerHeld)
            {
                _pointerHeld = false;
                EndHold();
            }

            base.OnPointerReleased(e);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            if (_pointerHeld)
            {
                _pointerHeld = false;
                _suppressClick = false;
                EndHold();
            }

            base.OnPointerCaptureLost(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.Enter)
            {
                if (_keyHeld == false)
                {
                    _keyHeld = true;
                    BeginHold();
                }

                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.Enter && _keyHeld)
            {
                _keyHeld = false;
                EndHold();
                e.Handled = true;
                return;
            }

            base.OnKeyUp(e);
        }

        private void OnHoldButtonClick(object? sender, RoutedEventArgs e)
        {
            if (_suppressClick)
            {
                _suppressClick = false;
                return;
            }

            // Assistive technology and tests may invoke the button without pointer or key events.
            // Treat that as a short hold so the control remains keyboard/automation accessible.
            BeginHold();
            _syntheticHoldTimer?.Stop();
            _syntheticHoldTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(700) };
            _syntheticHoldTimer.Tick += (_, _) =>
            {
                _syntheticHoldTimer?.Stop();
                _syntheticHoldTimer = null;
                EndHold();
            };
            _syntheticHoldTimer.Start();
        }

        private void BeginHold()
        {
            HoldStarted?.Invoke(this, EventArgs.Empty);
        }

        private void EndHold()
        {
            HoldEnded?.Invoke(this, EventArgs.Empty);
        }
    }
}

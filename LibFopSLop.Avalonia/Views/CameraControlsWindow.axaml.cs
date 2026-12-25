using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using LibFopSLop.Avalonia.Input;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The camera with buttons instead of Alt and the mouse (LLFloaterCamera, floater_camera.xml). A button works for as
    /// long as it is held down; a short press or the Enter key moves a small step.
    /// </summary>
    public partial class CameraControlsWindow : Window
    {
        private const float StepSeconds = 0.15f;
        private readonly Dictionary<Button, long> _held = [];

        public CameraControlsWindow()
        {
            InitializeComponent();
        }

        public CameraControlsWindow(MainViewModel viewModel)
            : this()
        {
            DataContext = viewModel;
            foreach (var button in Pads.GetLogicalDescendants().OfType<Button>())
            {
                var input = Enum.Parse<WorldCameraInput>((string)button.Tag!);
                var heldFor = 0f;
                button.PropertyChanged += (_, change) =>
                {
                    if (change.Property != Button.IsPressedProperty)
                    {
                        return;
                    }

                    if (button.IsPressed)
                    {
                        _held[button] = Stopwatch.GetTimestamp();
                    }
                    else if (_held.Remove(button, out var since))
                    {
                        heldFor = (float)Stopwatch.GetElapsedTime(since).TotalSeconds;
                    }

                    InputChanged?.Invoke(this, Input);
                };
                button.Click += (_, _) =>
                {
                    var rest = StepSeconds - heldFor;
                    heldFor = 0f;
                    if (rest > 0f)
                    {
                        viewModel.RenderCamera.ApplyCameraInput(input, rest);
                    }
                };
            }

            ResetButton.Click += (_, _) => viewModel.RenderCamera.ResetView();
            Closed += (_, _) =>
            {
                _held.Clear();
                InputChanged?.Invoke(this, WorldCameraInput.None);
            };
        }

        /// <summary>The directions of the buttons that are held down now.</summary>
        public event EventHandler<WorldCameraInput>? InputChanged;

        private WorldCameraInput Input =>
            _held.Keys.Aggregate(WorldCameraInput.None, static (sum, button) => sum | Enum.Parse<WorldCameraInput>((string)button.Tag!));
    }
}

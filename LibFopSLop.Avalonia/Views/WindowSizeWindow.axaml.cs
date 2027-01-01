using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Set Window Size (WS1, <c>LLFloaterWindowSize</c>): resizes the main window's client area in pixels.</summary>
    public partial class WindowSizeWindow : Window
    {
        private readonly MainWindow? _target;

        public WindowSizeWindow()
        {
            InitializeComponent();
        }

        public WindowSizeWindow(MainWindow target)
            : this()
        {
            _target = target;
            var (width, height) = target.ClientPixelSize;
            var (items, current) = WindowSizePresets.ForCurrent(width, height);
            PresetBox.ItemsSource = items;
            PresetBox.SelectedItem = current;
            SizeBox.Text = current.Value;
        }

        private void OnPresetChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (PresetBox.SelectedItem is WindowSizePreset preset)
            {
                SizeBox.Text = preset.Value;
            }
        }

        private void OnSetClick(object? sender, RoutedEventArgs e)
        {
            if (WindowSizePresets.TryParse(SizeBox.Text, out var width, out var height) == false)
            {
                StatusText.Show("Enter a size such as 1280 x 720.");
                return;
            }

            _target?.SetClientPixelSize(width, height);
            Close();
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
    }
}

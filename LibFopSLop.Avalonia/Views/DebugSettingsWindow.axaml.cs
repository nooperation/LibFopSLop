using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Debug settings (DS1, <c>LLFloaterSettingsDebug</c>).</summary>
    public partial class DebugSettingsWindow : Window
    {
        public DebugSettingsWindow()
        {
            InitializeComponent();
        }

        public DebugSettingsWindow(DebugSettingsViewModel settings)
            : this()
        {
            Settings = settings;
            DataContext = settings;
        }

        public DebugSettingsViewModel? Settings { get; }

        private void OnBoolChanged(object? sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { IsChecked: { } value } && Settings?.Selected is { IsBoolean: true } row && row.BoolValue != value)
            {
                Settings.SetBoolean(value);
            }
        }

        private void OnChoiceChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox { SelectedItem: string choice })
            {
                Settings?.SetChoice(choice);
            }
        }

        private void OnSetClick(object? sender, RoutedEventArgs e) => Settings?.CommitEdit();

        private void OnTextKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Settings?.CommitEdit();
                e.Handled = true;
            }
        }

        private void OnResetClick(object? sender, RoutedEventArgs e) => Settings?.ResetSelected();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}

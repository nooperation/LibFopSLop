using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>My Environments (EV1, <c>LLFloaterMyEnvironment</c>); double-click applies a row to yourself.</summary>
    public partial class MyEnvironmentsWindow : Window
    {
        public MyEnvironmentsWindow()
        {
            InitializeComponent();
        }

        public MyEnvironmentsWindow(MyEnvironmentsViewModel environments)
            : this()
        {
            Environments = environments;
            DataContext = environments;
            Closed += (_, _) => environments.Dispose();
        }

        public MyEnvironmentsViewModel? Environments { get; }

        private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (Environments?.ApplyCommand.CanExecute(null) == true)
            {
                Environments.ApplyCommand.Execute(null);
            }
        }

        private async void OnCopyUuidClick(object? sender, RoutedEventArgs e)
        {
            if (Environments?.Selected is { } selected && Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(selected.Item.Id.ToString("D"));
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}

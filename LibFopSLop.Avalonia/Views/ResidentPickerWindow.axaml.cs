using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Picks one or more residents; closes with a <see cref="ResidentPickerResult"/>, or null when cancelled.</summary>
    public partial class ResidentPickerWindow : Window
    {
        private readonly CancellationTokenSource _closed = new();

        public ResidentPickerWindow()
        {
            InitializeComponent();
            // On the way down: a row takes Enter and Space to choose itself
            ResidentList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        }

        public ResidentPickerWindow(ResidentPickerViewModel viewModel)
            : this()
        {
            DataContext = viewModel;
            Opened += (_, _) => QueryBox.Focus();
            Closed += (_, _) =>
            {
                _closed.Cancel();
                _closed.Dispose();
            };
        }

        private void OnQueryKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OnSearchClick(sender, e);
            }
        }

        private void OnListKeyDown(object? sender, KeyEventArgs e)
        {
            // The box in a row has its own Space
            if (e.Key == Key.Space && e.Source is ListBoxItem && ResidentList.SelectedItem is ResidentPickerRow row)
            {
                e.Handled = true;
                row.IsChosen = row.IsChosen == false;
            }
        }

        private async void OnSearchClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ResidentPickerViewModel viewModel)
            {
                await viewModel.SearchAsync(_closed.Token);
            }
        }

        private void OnAcceptClick(object? sender, RoutedEventArgs e)
        {
            if (DataContext is ResidentPickerViewModel { CanAccept: true } viewModel)
            {
                Close(viewModel.Result);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }
    }
}

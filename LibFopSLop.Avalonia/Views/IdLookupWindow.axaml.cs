using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>Tells what an ID belongs to (<see cref="MainViewModel.LookUpIdAsync"/>). Starts with the one on the clipboard.</summary>
    public partial class IdLookupWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly ObservableCollection<FoundId> _found = [];
        private CancellationTokenSource? _lookup;

        public IdLookupWindow()
        {
            InitializeComponent();
            FoundList.ItemsSource = _found;
        }

        public IdLookupWindow(MainViewModel owner, Guid? id)
            : this()
        {
            _owner = owner;
            Closed += (_, _) => _lookup?.Cancel();
            Opened += async (_, _) =>
            {
                IdBox.Focus();
                if (id is { } given)
                {
                    LookUp(given);
                }
                else
                {
                    await OfferClipboardAsync();
                }
            };
        }

        /// <summary>Something of the list is to be opened.</summary>
        public event Action<FoundId>? OpenRequested;

        public async void LookUp(Guid id)
        {
            if (_owner is not { } owner)
            {
                return;
            }

            _lookup?.Cancel();
            var lookup = new CancellationTokenSource();
            _lookup = lookup;
            IdBox.Text = id.ToString("D");
            IdBox.SelectAll();
            _found.Clear();
            StatusText.Show("Looking…");
            await owner.LookUpIdAsync(id, Add, lookup.Token);
            if (lookup.IsCancellationRequested == false)
            {
                StatusText.Show(_found.Count == 0
                    ? "Nothing here or on the grid is known by this ID. It may be an object in another region, or something that is private."
                    : string.Empty);
            }

            void Add(FoundId found)
            {
                if (ReferenceEquals(_lookup, lookup))
                {
                    _found.Add(found);
                    FoundList.SelectedIndex = FoundList.SelectedIndex < 0 ? 0 : FoundList.SelectedIndex;
                }
            }
        }

        private async Task OfferClipboardAsync()
        {
            try
            {
                var text = Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
                if (FoundId.FirstIn(text) is { } id && string.IsNullOrEmpty(IdBox.Text))
                {
                    IdBox.Text = id.ToString("D");
                    IdBox.SelectAll();
                }
            }
            catch (Exception)
            {
                // Another program holds the clipboard; the box stays empty
            }
        }

        private void OnLookUpClick(object? sender, RoutedEventArgs e)
        {
            if (FoundId.FirstIn(IdBox.Text) is { } id)
            {
                LookUp(id);
            }
            else
            {
                StatusText.Show("That is no ID. One looks like 12345678-1234-1234-1234-123456789abc.");
            }
        }

        private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            var found = FoundList.SelectedItem as FoundId;
            OpenButton.Content = found is { Action: not FoundIdAction.None } ? found.ActionText : "Open";
            OpenButton.IsEnabled = found is { Action: not FoundIdAction.None };
        }

        private void OnOpenClick(object? sender, RoutedEventArgs e) => OpenSelected();

        private void OnFoundDoubleTapped(object? sender, TappedEventArgs e) => OpenSelected();

        private void OpenSelected()
        {
            if (FoundList.SelectedItem is FoundId { Action: not FoundIdAction.None } found)
            {
                OpenRequested?.Invoke(found);
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}

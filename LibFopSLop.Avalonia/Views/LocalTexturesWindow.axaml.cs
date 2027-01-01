using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The texture picker's Local mode (LLFloaterTexturePicker with LLLocalBitmapMgr::feedScrollList): add image files,
    /// remove them, and in pick mode hand the selected file's texture id to the caller.
    /// </summary>
    public partial class LocalTexturesWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly Action<Guid>? _pick;

        public LocalTexturesWindow()
        {
            InitializeComponent();
        }

        public LocalTexturesWindow(MainViewModel owner, Action<Guid>? pick)
            : this()
        {
            _owner = owner;
            _pick = pick;
            UseButton.IsVisible = pick is not null;
            LocalTextureRegistry.Shared.Changed += OnRegistryChanged;
            Closed += (_, _) => LocalTextureRegistry.Shared.Changed -= OnRegistryChanged;
            Refresh(null);
        }

        private sealed record Row(LocalTextureUnit Unit)
        {
            public override string ToString() =>
                $"{Unit.ShortName}  ({Unit.Width} × {Unit.Height}){(Unit.Broken ? "  - not updating" : string.Empty)}";
        }

        /// <summary>Adds files without a dialog (diagnostics) and selects the last one added.</summary>
        public async Task<string?> AddFilesAsync(IEnumerable<string> paths)
        {
            if (_owner is null)
            {
                return "Not available.";
            }

            string? error = null;
            LocalTextureUnit? last = null;
            foreach (var path in paths)
            {
                var result = await _owner.AddLocalTextureAsync(path);
                error ??= result.Error;
                last = result.Unit ?? last;
            }

            Refresh(last?.TrackingId);
            StatusText.Text = error ?? (last is null ? string.Empty : $"Added {last.ShortName}.");
            return error;
        }

        private void OnRegistryChanged() => Dispatcher.UIThread.Post(() => Refresh((UnitList.SelectedItem as Row)?.Unit.TrackingId));

        private void Refresh(Guid? select)
        {
            var rows = LocalTextureRegistry.Shared.Snapshot().Select(unit => new Row(unit)).ToArray();
            var index = UnitList.SelectedIndex;
            UnitList.ItemsSource = rows;
            UnitList.SelectedItem = rows.FirstOrDefault(row => row.Unit.TrackingId == select);
            if (UnitList.SelectedItem is null)
            {
                UnitList.ChooseNear(Math.Max(index, 0));
            }

            RemoveButton.IsEnabled = rows.Length > 0;
            UseButton.IsEnabled = rows.Length > 0;
            if (rows.Length == 0)
            {
                StatusText.Text = "No files yet. Choose Add… to pick one or more images.";
            }
        }

        private async void OnAddClick(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Add local textures",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("Images") { Patterns = LocalImageDecoder.Extensions.Select(extension => "*" + extension).ToArray() },
                ],
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length > 0)
            {
                await AddFilesAsync(paths);
            }
        }

        private void OnRemoveClick(object? sender, RoutedEventArgs e)
        {
            if (UnitList.SelectedItem is Row row && _owner?.RemoveLocalTexture(row.Unit.TrackingId) == true)
            {
                StatusText.Text = $"Removed {row.Unit.ShortName}.";
            }
        }

        private void OnUseClick(object? sender, RoutedEventArgs e) => Use();

        private void OnUnitDoubleTapped(object? sender, TappedEventArgs e) => Use();

        private void Use()
        {
            if (_pick is null || UnitList.SelectedItem is not Row row)
            {
                return;
            }

            _pick(row.Unit.WorldId);
            Close();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    }
}

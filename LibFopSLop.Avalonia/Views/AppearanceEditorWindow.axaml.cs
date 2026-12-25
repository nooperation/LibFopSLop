using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Edit Appearance (LLSidepanelAppearance edit panel): worn wearable picker, name, the subpart slider sections and
    /// Save / Save As / Revert. Closing the window ends editing: unsaved previews revert and a save triggers a rebake.
    /// </summary>
    public partial class AppearanceEditorWindow : Window
    {
        /// <summary>Press time before a held hint starts morphing (PARAM_STEP_TIME_THRESHOLD, llscrollingpanelparam.cpp:43).</summary>
        private static readonly TimeSpan HintHoldThreshold = TimeSpan.FromSeconds(0.25);

        private readonly DispatcherTimer _hintHoldTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private AppearanceParamRow? _heldRow;
        private bool _heldMaximum;
        private bool _hintHeld;
        private long _hintPressedAt;
        private long _hintLastHold;

        public AppearanceEditorWindow()
        {
            InitializeComponent();
            // Buttons handle the press themselves, so the hold timing listens on the tunnel.
            AddHandler(PointerPressedEvent, OnHintPointerPressed, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, OnHintPointerReleased, RoutingStrategies.Tunnel);
            AddHandler(PointerCaptureLostEvent, (_, _) => StopHintHold(), RoutingStrategies.Tunnel);
            _hintHoldTimer.Tick += OnHintHoldTick;
            Closed += (_, _) => StopHintHold();
        }

        private static Button? HintButton(object? source)
        {
            for (var element = source as global::Avalonia.StyledElement; element is not null; element = element.Parent)
            {
                if (element is Button button && button.Classes.Contains("paramHint"))
                {
                    return button;
                }
            }

            return null;
        }

        private void OnHintPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (HintButton(e.Source) is not { DataContext: AppearanceParamRow row } button
                || e.GetCurrentPoint(button).Properties.IsLeftButtonPressed == false)
            {
                return;
            }

            _heldRow = row;
            _heldMaximum = Equals(button.Tag, "max");
            _hintHeld = false;
            _hintPressedAt = Stopwatch.GetTimestamp();
            _hintLastHold = _hintPressedAt;
            _hintHoldTimer.Start();
        }

        private void OnHintPointerReleased(object? sender, PointerReleasedEventArgs e) => StopHintHold();

        private void StopHintHold()
        {
            _hintHoldTimer.Stop();
            _heldRow = null;
        }

        /// <summary>onHintHeldDown: after the threshold the weight moves toward the held end every frame.</summary>
        private void OnHintHoldTick(object? sender, EventArgs e)
        {
            if (_heldRow is not { } row)
            {
                _hintHoldTimer.Stop();
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(_hintPressedAt, now) < HintHoldThreshold)
            {
                _hintLastHold = now;
                return;
            }

            _hintHeld = true;
            row.HoldTowardHint(_heldMaximum, (float)Stopwatch.GetElapsedTime(_hintLastHold, now).TotalSeconds);
            _hintLastHold = now;
        }

        /// <summary>A short click (or Enter/Space) steps a tenth of the range; the release that ends a hold does not.</summary>
        private void OnHintClick(object? sender, RoutedEventArgs e)
        {
            if (_hintHeld)
            {
                _hintHeld = false;
                return;
            }

            if (sender is Button { DataContext: AppearanceParamRow row } button)
            {
                row.StepTowardHint(Equals(button.Tag, "max"));
            }
        }

        public AppearanceEditorWindow(AppearanceEditorViewModel viewModel, MainViewModel? owner = null)
            : this()
        {
            ViewModel = viewModel;
            _owner = owner;
            DataContext = viewModel;
            // A local file saved again gets a new id; pending edits that use it follow (LLLocalBitmap::updateUserLayers).
            LocalTextureRegistry.Shared.WorldIdReplaced += OnLocalTextureReplaced;
            // The picker edits one section of the shown wearable; another selection would retarget it, so it cancels.
            viewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppearanceEditorViewModel.SelectedWearable))
                {
                    ActiveColorPicker?.Close(false);
                }
            };
            UnsavedChanges.Guard(this, () => viewModel.DescribeUnsaved() is { } names ? $"The changes to {names} are" : null);
            Closed += (_, _) =>
            {
                ActiveColorPicker?.Close(false);
                owner?.CancelPipette();
                LocalTextureRegistry.Shared.WorldIdReplaced -= OnLocalTextureReplaced;
                viewModel.Close();
            };
        }

        private readonly MainViewModel? _owner;

        public AppearanceEditorViewModel? ViewModel { get; }

        private void OnLocalTextureReplaced(LocalTextureUnit unit, Guid oldId, Guid newId)
        {
            Dispatcher.UIThread.Post(() => ViewModel?.ReplaceTextureId(oldId, newId == Guid.Empty ? LocalTextureRegistry.DefaultTexture : newId));
        }

        /// <summary>The picker's inventory tab (LLFloaterTexturePicker): the chosen texture's asset id goes into the slot.</summary>
        private void OnPickTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || sender is not Control { DataContext: AppearanceTextureRow row })
            {
                return;
            }

            new InventoryItemPickerWindow(_owner, InventoryPickKind.Texture, row.Set, row.Label).Show(this);
        }

        /// <summary>The picker's Local tab: a local file previews on the avatar; edits to the file reload it.</summary>
        private void OnLocalTextureClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || sender is not Control { DataContext: AppearanceTextureRow row })
            {
                return;
            }

            new LocalTexturesWindow(_owner, row.Set).Show(this);
        }

        /// <summary>The texture picker's pipette: the next world click puts that face's texture in the slot.</summary>
        private void OnTexturePipetteClick(object? sender, RoutedEventArgs e)
        {
            if (_owner is null || sender is not Control { DataContext: AppearanceTextureRow row })
            {
                return;
            }

            _owner.BeginPipette(material =>
            {
                if (material is not null && material.TextureId != Guid.Empty)
                {
                    row.Set(material.TextureId);
                }
            });
        }

        private void OnPickColorClick(object? sender, RoutedEventArgs e)
        {
            if (sender is Control { DataContext: AppearanceEditSection section })
            {
                _ = OpenColorPickerAsync(section);
            }
        }

        /// <summary>The open colour picker (diagnostics), or null.</summary>
        public ColorPickerWindow? ActiveColorPicker { get; private set; }

        /// <summary>
        /// The colour swatch's floater (LLColorSwatchCtrl::showPicker): with "Apply now" each change previews on the wearable;
        /// OK keeps the colour, Cancel or closing restores the original (LLFloaterColorPicker::cancelSelection).
        /// </summary>
        public async Task<bool> OpenColorPickerAsync(AppearanceEditSection section)
        {
            if (ActiveColorPicker is not null || section.IsColor == false)
            {
                return false;
            }

            var (red, green, blue) = section.ColorChannels;
            var picker = new ColorPickerViewModel(red, green, blue, _owner?.CustomColorPalette, _owner?.ColorPickerApplyImmediately ?? true);
            var applied = false;
            void Apply(float r, float g, float b)
            {
                applied = true;
                section.SetColor(r, g, b);
            }

            picker.ColorChanged += Apply;
            if (_owner is { } owner)
            {
                picker.CustomPaletteChanged += palette => owner.CustomColorPalette = palette;
            }

            if (_owner is { } pipetteOwner)
            {
                picker.PipetteRequested += () => pipetteOwner.BeginPipette(material => picker.ApplyPipette(material?.Color));
                picker.PipetteCancelled += pipetteOwner.CancelPipette;
            }

            // Not modal: the pipette needs clicks in the world while the picker is open.
            var window = new ColorPickerWindow(picker);
            var closed = new TaskCompletionSource<bool>();
            window.Closed += (_, _) => closed.TrySetResult(window.Accepted);
            ActiveColorPicker = window;
            try
            {
                window.Show(this);
                var accepted = await closed.Task;
                if (picker.IsPipetteActive)
                {
                    _owner?.CancelPipette();
                }
                if (_owner is { } settingsOwner)
                {
                    settingsOwner.ColorPickerApplyImmediately = picker.ApplyImmediately;
                }

                if (accepted)
                {
                    section.SetColor(picker.Red, picker.Green, picker.Blue);
                }
                else if (applied)
                {
                    section.SetColor(picker.OriginalRed, picker.OriginalGreen, picker.OriginalBlue);
                }

                return accepted;
            }
            finally
            {
                picker.ColorChanged -= Apply;
                ActiveColorPicker = null;
            }
        }

        private static readonly FilePickerFileType s_numbersFile = new("Appearance files") { Patterns = ["*.xml"] };

        private async void OnLoadNumbersClick(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Load numbers", FileTypeFilter = [s_numbersFile] });
            if (files is [var file] && file.TryGetLocalPath() is { } path)
            {
                await LoadNumbersAsync(path);
            }
        }

        private async void OnSaveNumbersClick(object? sender, RoutedEventArgs e)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save numbers",
                SuggestedFileName = string.Concat((ViewModel?.Name ?? "Shape").Split(Path.GetInvalidFileNameChars())) + ".xml",
                DefaultExtension = "xml",
                FileTypeChoices = [s_numbersFile],
            });
            if (file?.TryGetLocalPath() is { } path)
            {
                await SaveNumbersAsync(path);
            }
        }

        public async Task LoadNumbersAsync(string path)
        {
            if (ViewModel is not { } editor)
            {
                return;
            }

            try
            {
                if (new FileInfo(path).Length > WearableNumbersFile.LargestFile)
                {
                    throw new InvalidDataException("This is not an appearance file.");
                }

                var count = editor.LoadNumbers(await File.ReadAllTextAsync(path));
                DiagnosticsHub.Record("appearance-numbers", "Loaded.", new { file = Path.GetFileName(path), count });
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                editor.Tell(exception.Message);
                DiagnosticsHub.Record("appearance-numbers", "Not loaded.", new { file = Path.GetFileName(path), error = exception.Message });
            }
        }

        public async Task SaveNumbersAsync(string path)
        {
            if (ViewModel is not { } editor || editor.WriteNumbers() is not { } text)
            {
                return;
            }

            try
            {
                await File.WriteAllTextAsync(path, text);
                editor.Tell($"Saved as {Path.GetFileName(path)}.");
                DiagnosticsHub.Record("appearance-numbers", "Saved.", new { file = Path.GetFileName(path), characters = text.Length });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                editor.Tell($"The file could not be saved: {exception.Message}");
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

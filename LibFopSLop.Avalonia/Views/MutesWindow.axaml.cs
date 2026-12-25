using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class MutesWindow : Window
    {
        private MutesViewModel? _viewModel;

        public MutesWindow()
        {
            InitializeComponent();
        }

        public MutesWindow(MainViewModel owner)
            : this()
        {
            _viewModel = new MutesViewModel(owner)
            {
                PromptTextAsync = async (title, label, initial) =>
                    await new TextPromptWindow(title, label, initial).ShowDialog<string?>(this),
                SaveRequested = async suggested => (await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save the mute list",
                    SuggestedFileName = suggested,
                    DefaultExtension = "txt",
                    FileTypeChoices = [new FilePickerFileType("Mute list") { Patterns = ["*.txt"] }],
                }))?.TryGetLocalPath(),
                OpenRequested = async () => await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Choose a mute list",
                    FileTypeFilter = [new FilePickerFileType("Mute lists") { Patterns = ["*.txt", "*.cached_mute"] }, FilePickerFileTypes.All],
                }) is [var file] ? file.TryGetLocalPath() : null,
            };
            var closed = new CancellationTokenSource();
            _viewModel.Closed = closed.Token;
            Closed += (_, _) => closed.Cancel();
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };

            void OnBlockListChanged(object? sender, EventArgs e) => _viewModel.ShowEntries();
            owner.BlockListChanged += OnBlockListChanged;
            Closed += (_, _) => owner.BlockListChanged -= OnBlockListChanged;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

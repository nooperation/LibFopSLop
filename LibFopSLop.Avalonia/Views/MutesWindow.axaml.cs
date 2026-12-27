using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class MutesWindow : Window
    {
        private MutesViewModel? _viewModel;
        private MainViewModel? _owner;

        public MutesWindow()
        {
            InitializeComponent();
        }

        public MutesWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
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

        private void OnEntryContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is not { } owner || _viewModel is not { } viewModel || ResidentMenu.RowOf<MuteEntryRow>(EntryList, e) is not { } row)
            {
                return;
            }

            viewModel.SelectedEntry = row;
            var menu = new ContextMenu();
            // The menu of a resident whose text is blocked has "Unblock" already
            if (row.IsResident == false || owner.DescribeForMenu(row.Entry.Id).IsBlocked == false)
            {
                menu.Items.Add(ResidentMenu.CreateMenuItem("Unmute", () => viewModel.RemoveCommand.Execute(null)));
                menu.Items.Add(new Separator());
            }

            if (row.IsResident)
            {
                ResidentMenu.AddTo(menu.Items, owner, this, row.Entry.Id, row.Name);
            }
            else
            {
                menu.Items.Add(ResidentMenu.CreateMenuItem("Copy name", () => ResidentMenu.Run(owner, () => ResidentMenu.CopyAsync(owner, this, row.Name, "Name copied to the clipboard."))));
                if (row.Entry.Id != Guid.Empty)
                {
                    menu.Items.Add(ResidentMenu.CreateMenuItem("Copy UUID", () => ResidentMenu.Run(owner, () => ResidentMenu.CopyAsync(owner, this, row.Entry.Id.ToString("D"), "UUID copied to the clipboard."))));
                }
            }

            menu.Open(EntryList);
            e.Handled = true;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

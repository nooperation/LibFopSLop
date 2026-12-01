using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class InventoryWindow : Window
    {
        private readonly InventoryViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public InventoryWindow()
        {
            InitializeComponent();
        }

        public InventoryWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            _viewModel = new InventoryViewModel(owner)
            {
                PromptTextAsync = async (title, label, initial) =>
                    await new TextPromptWindow(title, label, initial).ShowDialog<string?>(this),
                PromptAttachmentAsync = async name =>
                    await new AttachWindow(name).ShowDialog<AttachmentPoint?>(this),
                PickFolderAsync = async roots =>
                    await new FolderPickerWindow(roots).ShowDialog<InventoryTreeNodeViewModel?>(this),
            };
            _viewModel.OpenEditorRequested += OnOpenEditorRequested;
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        private void OnOpenEditorRequested(object? sender, InventoryEditorRequest request)
        {
            if (_owner is null)
            {
                return;
            }

            new EditorWindow(_owner, request.ItemId, request.Name, request.Kind, request.Source).Show(this);
        }

        private async void OnTreeDoubleTapped(object? sender, TappedEventArgs e)
        {
            if (_viewModel?.SelectedNode is not { } node || node.IsFolder == true)
            {
                return;
            }

            await _viewModel.ActivateNodeAsync(node);
        }

        private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || _viewModel?.SelectedNode is not { } node)
            {
                return;
            }

            e.Handled = true;
            await _viewModel.ActivateNodeAsync(node);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

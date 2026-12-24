using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The object-contents floater equivalent: lists the task inventory of an object the agent may
    /// open (LLViewerObject::allowOpen). Opened by the Open click action or the context menu.
    /// </summary>
    public partial class ObjectContentsWindow : Window
    {
        private readonly ObjectContentsViewModel? _viewModel;
        private readonly MainViewModel? _owner;

        public ObjectContentsWindow()
        {
            InitializeComponent();
        }

        public ObjectContentsWindow(MainViewModel owner, Guid objectId, string objectName)
            : this()
        {
            _owner = owner;
            _viewModel = new ObjectContentsViewModel(owner, objectId, objectName);
            DataContext = _viewModel;
            Opened += async (_, _) => await _viewModel.LoadAsync();
        }

        /// <summary>Retargets an already-open contents window at another object.</summary>
        public void ShowObject(Guid objectId, string objectName)
        {
            if (_viewModel is not null)
            {
                _ = _viewModel.ShowObjectAsync(objectId, objectName);
            }
        }

        /// <summary>
        /// LLPanelObjectInventory opens a script with LLLiveLSLEditor (the in-object editor). The library checks the
        /// object and script permissions when it reads the source.
        /// </summary>
        public EditorWindow? OpenScript(ObjectContentsItemViewModel item)
        {
            if (_viewModel is null || _owner is null || item.IsScript == false)
            {
                return null;
            }

            // RLV @viewscript covers scripts in objects as well as in inventory (RlvUIEnabler's preview_script filter).
            if (_owner.RlvPermits(RlvViewerFeature.Script) == false)
            {
                return null;
            }

            var editor = new EditorWindow(
                _owner,
                item.ItemId,
                item.Name,
                EditorKind.Script,
                LibFopSLop.Client.InventorySource.Personal,
                new ObjectScriptTarget(_viewModel.ObjectId, _viewModel.ObjectName, item.Runtime, item.Running));
            // The live editor is its own floater: closing the contents window must not close it (owned windows close
            // with their owner), so it hangs off the contents window's owner.
            if (Owner is Window owner)
            {
                editor.Show(owner);
            }
            else
            {
                editor.Show();
            }

            return editor;
        }

        private void OnItemDoubleTapped(object? sender, global::Avalonia.Input.TappedEventArgs e)
        {
            if (_viewModel?.SelectedItem is { IsScript: true } item)
            {
                OpenScript(item);
                e.Handled = true;
            }
        }

        private void OnItemsKeyDown(object? sender, global::Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key == global::Avalonia.Input.Key.Enter && _viewModel?.SelectedItem is { IsScript: true } item)
            {
                OpenScript(item);
                e.Handled = true;
            }
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

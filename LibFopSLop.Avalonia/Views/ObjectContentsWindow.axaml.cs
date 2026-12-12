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

        public ObjectContentsWindow()
        {
            InitializeComponent();
        }

        public ObjectContentsWindow(MainViewModel owner, Guid objectId, string objectName)
            : this()
        {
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

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class SearchWindow : Window
    {
        private readonly MainViewModel? _owner;

        public SearchWindow()
        {
            InitializeComponent();
        }

        public SearchWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            DataContext = new SearchViewModel(owner);
        }

        private void OnResultContextRequested(object? sender, ContextRequestedEventArgs e)
        {
            if (_owner is null
                || e.Source is not Visual source
                || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not SearchResultRow row
                || row.AgentId == Guid.Empty)
            {
                return;
            }

            var menu = ResidentMenu.Build(_owner, this, row.AgentId, row.Title);
            menu.Open(ResultsList);
            e.Handled = true;
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

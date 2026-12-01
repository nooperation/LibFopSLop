using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class EditorWindow : Window
    {
        public EditorWindow()
        {
            InitializeComponent();
        }

        public EditorWindow(
            MainViewModel owner,
            Guid itemId,
            string name,
            EditorKind kind,
            InventorySource source)
            : this()
        {
            var viewModel = new EditorViewModel(owner, itemId, name, kind, source);
            DataContext = viewModel;
            Opened += (_, _) =>
            {
                if (viewModel.ReloadCommand.CanExecute(null))
                {
                    viewModel.ReloadCommand.Execute(null);
                }
            };
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

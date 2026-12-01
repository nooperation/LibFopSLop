using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class ProfileWindow : Window
    {
        public ProfileWindow()
        {
            InitializeComponent();
        }

        public ProfileWindow(MainViewModel owner, Guid agentId, string name)
            : this()
        {
            var viewModel = new ProfileViewModel(owner, agentId, name);
            DataContext = viewModel;
            Opened += (_, _) =>
            {
                if (viewModel.LoadCommand.CanExecute(null))
                {
                    viewModel.LoadCommand.Execute(null);
                }
            };
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

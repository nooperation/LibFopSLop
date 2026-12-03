using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    public partial class GroupWindow : Window
    {
        private readonly GroupWindowViewModel? _viewModel;

        public GroupWindow()
        {
            InitializeComponent();
        }

        public GroupWindow(MainViewModel owner, Guid groupId, string groupName, int initialTab = 0)
            : this()
        {
            _viewModel = new GroupWindowViewModel(owner, groupId, groupName);
            DataContext = _viewModel;
            Opened += (_, _) =>
            {
                SelectTab(initialTab);
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }

                if (initialTab == 2 && _viewModel.RequestNoticesCommand.CanExecute(null))
                {
                    _viewModel.RequestNoticesCommand.Execute(null);
                }
            };
            Closed += (_, _) => _viewModel.Detach();
        }

        public void SelectTab(int index)
        {
            if (index >= 0 && index < Tabs.Items.Count)
            {
                Tabs.SelectedIndex = index;
            }
        }

        private void OnGroupImageClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel?.GroupImage is not { } image)
            {
                return;
            }

            new ImageViewerWindow(
                $"Group picture — {_viewModel.GroupName}",
                _viewModel.GroupImageAlt,
                image,
                _viewModel.GroupImageAssetId,
                $"Group picture for {_viewModel.GroupName}. Uploader and upload date are not reported by the group service.").Show(this);
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.Views
{
    public partial class AboutLandWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly AboutLandViewModel? _viewModel;

        public AboutLandWindow()
        {
            InitializeComponent();
        }

        public AboutLandWindow(MainViewModel owner, SimParcelProperties parcel)
            : this()
        {
            _owner = owner;
            _viewModel = new AboutLandViewModel(owner, parcel);
            DataContext = _viewModel;
            _viewModel.ResidentProfileRequested += (_, agentId) =>
                _owner.RequestResidentProfile(agentId, _viewModel.OwnerName);
            _viewModel.GroupInfoRequested += (_, groupId) =>
                _owner.RequestGroupInfo(groupId, _viewModel.OwnerName);
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.OpenOwner();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

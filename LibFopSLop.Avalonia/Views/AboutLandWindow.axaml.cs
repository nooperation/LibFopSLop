using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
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
            Closed += (_, _) => _viewModel.Close();
            Opened += (_, _) =>
            {
                if (_viewModel.RefreshCommand.CanExecute(null))
                {
                    _viewModel.RefreshCommand.Execute(null);
                }
            };
        }

        private async void OnShowObjectsClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && sender is Button { Tag: ParcelReturnType type })
            {
                await viewModel.ShowObjectsAsync(type);
            }
        }

        private async void OnReturnObjectsClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel && sender is Button { Tag: ParcelReturnType type })
            {
                await viewModel.ReturnObjectsAsync(type);
            }
        }

        private async void OnRefreshObjectsClick(object? sender, RoutedEventArgs e) => await (_viewModel?.RefreshObjectsAsync() ?? Task.CompletedTask);

        private async void OnSetAutoReturnClick(object? sender, RoutedEventArgs e) => await (_viewModel?.SetAutoReturnAsync() ?? Task.CompletedTask);

        private void OnObjectOwnerClick(object? sender, RoutedEventArgs e) => _viewModel?.OpenSelectedOwner();

        private void OnOwnerClick(object? sender, RoutedEventArgs e)
        {
            _viewModel?.OpenOwner();
        }

        private async void OnAddResidentClick(object? sender, RoutedEventArgs e)
        {
            if (_viewModel is { } viewModel)
            {
                await viewModel.AddToListAsync(IsBanButton(sender), picker => new ResidentPickerWindow(picker).ShowDialog<ResidentPickerResult?>(this));
            }
        }

        private async void OnRemoveResidentClick(object? sender, RoutedEventArgs e)
        {
            var isBan = IsBanButton(sender);
            var chosen = (isBan ? BannedList : AllowedList).SelectedItems?.OfType<LandAccessRow>().Select(static row => row.Id).ToArray() ?? [];
            if (_viewModel is { } viewModel)
            {
                await viewModel.RemoveFromListAsync(isBan, chosen);
            }
        }

        private static bool IsBanButton(object? sender) => sender is Button { Tag: "banned" };

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

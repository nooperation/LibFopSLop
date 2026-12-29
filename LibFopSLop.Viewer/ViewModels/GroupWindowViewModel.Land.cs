using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The land the group owns, anywhere on the grid.</summary>
    public sealed partial class GroupWindowViewModel
    {
        private bool _landLoading;
        private LandHoldingRow? _selectedParcel;

        public LandHoldingRow? SelectedParcel
        {
            get => _selectedParcel;
            set
            {
                if (SetProperty(ref _selectedParcel, value))
                {
                    OnPropertyChanged(nameof(HasSelectedParcel));
                    OnPropertyChanged(nameof(CanTeleportToParcel));
                }
            }
        }

        public bool HasSelectedParcel => SelectedParcel is not null;
        public bool CanTeleportToParcel => SelectedParcel is not null && _owner.RlvAllowsTeleportToLocation;

        private async Task LoadLandAsync(SecondLifeClient client)
        {
            if (_landLoading)
            {
                return;
            }

            _landLoading = true;
            LandStatus = "Asking for the group's land…";
            try
            {
                var land = GroupLand.From(await client.Parcels.QueryGroupPlacesAsync(GroupId, _owner.SessionToken).ConfigureAwait(true));
                GroupParcels.Clear();
                foreach (var parcel in land.Parcels)
                {
                    GroupParcels.Add(parcel);
                }

                LandStatus = land.Summary;
                DiagnosticsHub.Record("group", "Group land read.", new { group = GroupId, parcels = land.Parcels.Count, land.Contributed, land.InUse });
            }
            catch (OperationCanceledException)
            {
                LandStatus = "The connection was closed.";
            }
            catch (Exception exception)
            {
                LandStatus = $"The group's land could not be read. {ErrorText.Describe(exception)}";
                DiagnosticsHub.Record("group", "Group land failed.", new { group = GroupId, error = exception.Message });
            }
            finally
            {
                _landLoading = false;
            }
        }

        public async Task TeleportToParcelAsync()
        {
            if (SelectedParcel is { } parcel && CanTeleportToParcel)
            {
                // The reply has no height worth using; the official viewer keeps the agent's
                await _owner.TeleportToHistoryEntryAsync(parcel.Entry with { GlobalZ = _owner.Client?.Avatar.Location?.Position.Z ?? 0 }).ConfigureAwait(true);
            }
        }

        public void ShowParcelOnMap()
        {
            if (SelectedParcel is { } parcel)
            {
                _owner.ShowTeleportHistoryEntryOnMap(parcel.Entry);
            }
        }
    }
}

using System.Globalization;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The Objects tab: how many objects the land holds and whose, returning them, and the automatic return (LLPanelLandObjects, llfloaterland.cpp:1126-1870).</summary>
    public sealed partial class AboutLandViewModel
    {
        private const int NoAutomaticReturn = 0;
        private LandObjectOwnerRow? _selectedOwner;
        private string _autoReturnText = "0";
        private bool _isReturning;

        public string RegionCapacityText => LandObjects.CapacityText(_parcel, _owner.RegionObjectCapacity);
        public string LandUseText => LandObjects.UseText(_parcel, _owner.RegionObjectCapacity);
        public string OwnerObjectsText => _parcel.OwnerPrims.ToString("N0", CultureInfo.CurrentCulture);
        public string GroupObjectsText => _parcel.GroupPrims.ToString("N0", CultureInfo.CurrentCulture);
        public string OtherObjectsText => _parcel.OtherPrims.ToString("N0", CultureInfo.CurrentCulture);
        public string SelectedObjectsText => _parcel.SelectedPrims.ToString("N0", CultureInfo.CurrentCulture);

        public bool CanReturnAny => CanReturn(ParcelReturnType.List);
        public bool CanReturnOwned => _parcel.OwnerPrims > 0 && CanReturn(ParcelReturnType.Owner);
        public bool CanReturnGroup => _parcel.GroupPrims > 0 && CanReturn(ParcelReturnType.Group);
        public bool CanReturnOther => _parcel.OtherPrims > 0 && CanReturn(ParcelReturnType.Other);
        public bool CanReturnSelected => _selectedOwner is not null && CanReturnAny;

        /// <summary>Minutes after which objects of others go back to them; 0 for never.</summary>
        public string AutoReturnText
        {
            get => _autoReturnText;
            set => SetProperty(ref _autoReturnText, value);
        }

        public string AutoReturnSummary => _parcel.OtherCleanTime == NoAutomaticReturn
            ? "Objects of others stay until someone returns them."
            : $"Objects of others go back to them after {_parcel.OtherCleanTime:N0} {(_parcel.OtherCleanTime == 1 ? "minute" : "minutes")}.";

        public LandObjectOwnerRow? SelectedOwner
        {
            get => _selectedOwner;
            set
            {
                if (SetProperty(ref _selectedOwner, value))
                {
                    OnPropertyChanged(nameof(CanReturnSelected));
                    OnPropertyChanged(nameof(HasSelectedOwner));
                }
            }
        }

        public bool HasSelectedOwner => _selectedOwner is not null;

        public void OpenSelectedOwner()
        {
            if (_selectedOwner is { } row)
            {
                (row.IsGroupOwned ? GroupInfoRequested : ResidentProfileRequested)?.Invoke(this, row.OwnerId);
            }
        }

        /// <summary>Outlines the objects in the world; the simulator says which they are.</summary>
        public async Task ShowObjectsAsync(ParcelReturnType type)
        {
            if (_owner.Client is not { } client || OwnersOf(type) is not { } owners)
            {
                return;
            }

            try
            {
                await client.Parcels.SelectObjectsAsync(_parcel.LocalId, type, owners, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                Status = "Asked the region to outline these objects.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        public async Task ReturnObjectsAsync(ParcelReturnType type)
        {
            if (_isReturning || _owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm || OwnersOf(type) is not { } owners)
            {
                return;
            }

            _isReturning = true;
            NotifyObjects();
            try
            {
                await client.Parcels.SelectObjectsAsync(_parcel.LocalId, type, owners, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                if (await confirm("Return objects?", LandObjects.ReturnQuestion(type, _parcel, OwnerName, _accessGroupName, _selectedOwner)).ConfigureAwait(true))
                {
                    await client.Parcels.ReturnObjectsAsync(_parcel.LocalId, type, owners, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                    Status = "Asked the region to return these objects.";
                    DiagnosticsHub.Record("land", "Objects returned.", new { parcel = _parcel.LocalId, type = type.ToString(), owners });

                    // The region takes them away before it counts again
                    await Task.Delay(TimeSpan.FromSeconds(2), _owner.SessionToken).ConfigureAwait(true);
                    await RefreshObjectsAsync().ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            _isReturning = false;
            _owner.OutlineObjects([]);
            NotifyObjects();
        }

        public async Task RefreshObjectsAsync()
        {
            if (_owner.Client is { } client)
            {
                await LoadParcelAsync(client, _owner.SessionToken).ConfigureAwait(true);
                await LoadObjectsAsync(client, _owner.SessionToken).ConfigureAwait(true);
            }
        }

        public async Task SetAutoReturnAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            if (LandObjects.TryReadMinutes(AutoReturnText, out var minutes) == false)
            {
                Status = "Enter whole minutes, or 0 to never return objects.";
                return;
            }

            try
            {
                await client.Parcels.SetOtherCleanTimeAsync(_parcel.LocalId, minutes, cancellationToken: _owner.SessionToken).ConfigureAwait(true);
                await LoadParcelAsync(client, _owner.SessionToken).ConfigureAwait(true);
                Status = _parcel.OtherCleanTime == minutes ? AutoReturnSummary : "The region kept its earlier return time.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("land", "Return time set.", new { parcel = _parcel.LocalId, asked = minutes, now = _parcel.OtherCleanTime });
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Stops listening and takes the outlines away with the window.</summary>
        public void Close()
        {
            _owner.ParcelObjectOwnersReceived -= OnMoreObjectOwners;
            _owner.OutlineObjects([]);
        }

        /// <summary>Later pages of a long owner list carry no parcel, so they belong to the list that was just read.</summary>
        private async void OnMoreObjectOwners(object? sender, ParcelObjectOwnersReceivedEvent page)
        {
            if (page.ParcelLocalId != 0 || ObjectOwners.Count == 0 || _owner.Client is not { } client)
            {
                return;
            }

            try
            {
                await AddOwnersAsync(client, page.Owners, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private bool CanReturn(ParcelReturnType type) => _isReturning == false && _owner.Client?.Parcels.CanReturnObjects(_parcel, type) == true;

        /// <summary>The owners a request names: only that of the list does. Null when nobody is chosen there.</summary>
        private IReadOnlyList<Guid>? OwnersOf(ParcelReturnType type)
        {
            if (type != ParcelReturnType.List)
            {
                return [];
            }

            return _selectedOwner is { } row ? [row.OwnerId] : null;
        }

        private void NotifyObjects()
        {
            AutoReturnText = _parcel.OtherCleanTime.ToString(CultureInfo.InvariantCulture);
            OnPropertyChanged(nameof(RegionCapacityText));
            OnPropertyChanged(nameof(LandUseText));
            OnPropertyChanged(nameof(OwnerObjectsText));
            OnPropertyChanged(nameof(GroupObjectsText));
            OnPropertyChanged(nameof(OtherObjectsText));
            OnPropertyChanged(nameof(SelectedObjectsText));
            OnPropertyChanged(nameof(AutoReturnSummary));
            OnPropertyChanged(nameof(CanReturnAny));
            OnPropertyChanged(nameof(CanReturnOwned));
            OnPropertyChanged(nameof(CanReturnGroup));
            OnPropertyChanged(nameof(CanReturnOther));
            OnPropertyChanged(nameof(CanReturnSelected));
        }
    }

    /// <summary>The words of the Objects tab.</summary>
    internal static class LandObjects
    {
        internal static string CapacityText(SimParcelProperties parcel, uint regionCapacity)
        {
            var (used, maximum) = ObjectWeightsViewModel.LandCapacity(parcel.SimWideTotalPrims, parcel.SimWideMaxPrims, regionCapacity);
            return used > maximum
                ? $"{used:N0} of {maximum:N0} ({used - maximum:N0} will be deleted)"
                : $"{used:N0} of {maximum:N0} ({maximum - used:N0} free)";
        }

        /// <summary>The bonus counts towards the land, but never past what the region holds (llfloaterland.cpp:1282-1300).</summary>
        internal static string UseText(SimParcelProperties parcel, uint regionCapacity)
        {
            var maximum = (int)MathF.Round(parcel.MaxPrims * parcel.PrimBonus);
            if (regionCapacity > 0)
            {
                maximum = (int)Math.Min(maximum, regionCapacity);
            }

            var bonus = parcel.PrimBonus == 1 ? string.Empty : $", with the region's object bonus of {parcel.PrimBonus:0.##}";
            return $"{parcel.TotalPrims:N0} of {maximum:N0}{bonus}";
        }

        internal static bool TryReadMinutes(string text, out int minutes) =>
            int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes);

        /// <summary>The questions of ReturnObjectsOwnedByUser, ReturnObjectsDeededToGroup and ReturnObjectsNotOwnedByUser (notifications.xml).</summary>
        internal static string ReturnQuestion(ParcelReturnType type, SimParcelProperties parcel, string ownerName, string groupName, LandObjectOwnerRow? chosen)
        {
            const string Deeded = " Objects given to a group go back to who had them before; those that may not be passed on are deleted.";
            return type switch
            {
                ParcelReturnType.Owner => $"Return all {Count(parcel.OwnerPrims)} of {ownerName}, who owns this land?{(parcel.IsGroupOwned ? Deeded : string.Empty)}",
                ParcelReturnType.Group => $"Return all {Count(parcel.GroupPrims)} set to the group {groupName} to their owners?{Deeded}",
                ParcelReturnType.Other => $"Return all {Count(parcel.OtherPrims)} that belong neither to {ownerName} nor to the group of this land to their owners?{Deeded}",
                _ => $"Return all {Count(chosen?.Count ?? 0)} of {chosen?.Name} on this land?{(chosen?.IsGroupOwned == true ? Deeded : string.Empty)}",
            };
        }

        private static string Count(int count) => $"{count:N0} {(count == 1 ? "object" : "objects")}";
    }
}

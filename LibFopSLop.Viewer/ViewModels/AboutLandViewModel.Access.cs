using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Changing who may enter (LLPanelLandAccess). The rules are saved with the rest of the land; the lists change at once, as
    /// in the official viewer. The grid takes a whole list each time, so it is read again just before.
    /// </summary>
    public sealed partial class AboutLandViewModel
    {
        private const ulong ManageAllowed = 1UL << 29;
        private const ulong ManageBanned = 1UL << 30;

        /// <summary>LLFloaterBanDuration has "always" or a number of hours up to a year.</summary>
        private static readonly (string Name, int Hours)[] s_durations =
        [
            ("Always", 0),
            ("1 hour", 1),
            ("4 hours", 4),
            ("1 day", 24),
            ("1 week", 168),
            ("30 days", 720),
            ("1 year", 8766),
        ];

        private ParcelAccessRules _accessRules = new();
        private string _accessGroupName = string.Empty;
        private bool _isChangingLists;

        /// <summary>False when the region lets nobody restrict access (RegionAllowAccessOverride).</summary>
        public bool CanManageAccess => _parcel.AllowAccessOverride && (IsEstateManager || IsParcelOwner || HasGroupPower(ManageAllowed));
        public bool CanManageBans => IsEstateManager || IsParcelOwner || HasGroupPower(ManageBanned);
        public bool CanChangeAllowed => CanManageAccess && _isChangingLists == false;
        public bool CanChangeBanned => CanManageBans && _isChangingLists == false;

        public bool IsPublicAccess
        {
            get => _accessRules.IsPublic;
            set => ChangeRules(_accessRules with { IsPublic = value });
        }

        public bool NeedsPaymentInfo
        {
            get => _accessRules.NeedsPaymentInfo;
            set => ChangeRules(_accessRules with { NeedsPaymentInfo = value });
        }

        public bool NeedsAge
        {
            get => _accessRules.NeedsAge;
            set => ChangeRules(_accessRules with { NeedsAge = value });
        }

        public bool AllowsGroup
        {
            get => _accessRules.AllowsGroup;
            set => ChangeRules(_accessRules with { AllowsGroup = value });
        }

        public bool SellsPasses
        {
            get => _accessRules.SellsPasses;
            set => ChangeRules(_accessRules with { SellsPasses = value });
        }

        public decimal? PassPrice
        {
            get => _accessRules.PassPrice;
            set => ChangeRules(_accessRules with { PassPrice = (int)(value ?? _accessRules.PassPrice) });
        }

        public decimal? PassHours
        {
            get => (decimal)_accessRules.PassHours;
            set => ChangeRules(_accessRules with { PassHours = (float)(value ?? (decimal)_accessRules.PassHours) });
        }

        // What has a meaning with the other rules; who may not change them can still read them all
        public bool HasVisitorLimits => CanManageAccess == false || IsPublicAccess;
        public bool HasPasses => CanManageAccess == false || IsPublicAccess == false;
        public bool HasPassPrice => CanManageAccess == false || (HasPasses && SellsPasses);
        public bool HasGroup => CanManageAccess == false || _parcel.GroupId != Guid.Empty;
        public string AllowGroupText => _accessGroupName.Length == 0 ? "Allow the parcel's group" : $"Allow the group {_accessGroupName}";

        private void ChangeRules(ParcelAccessRules rules)
        {
            if (rules != _accessRules)
            {
                _accessRules = rules;
                NotifyAccess();
            }
        }

        private void NotifyAccess()
        {
            foreach (var name in new[]
            {
                nameof(IsPublicAccess), nameof(NeedsPaymentInfo), nameof(NeedsAge), nameof(AllowsGroup), nameof(SellsPasses), nameof(PassPrice),
                nameof(PassHours), nameof(HasVisitorLimits), nameof(HasPasses), nameof(HasPassPrice), nameof(HasGroup), nameof(AllowGroupText),
                nameof(CanManageAccess), nameof(CanManageBans), nameof(CanChangeAllowed), nameof(CanChangeBanned),
            })
            {
                OnPropertyChanged(name);
            }
        }

        private async Task LoadAccessGroupNameAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_parcel.GroupId == Guid.Empty)
            {
                return;
            }

            try
            {
                var group = client.Names.FindCachedGroupName(_parcel.GroupId)
                    ?? await client.Names.ResolveGroupNameAsync(_parcel.GroupId, token).ConfigureAwait(true);
                _accessGroupName = group.Name;
                OnPropertyChanged(nameof(AllowGroupText));
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // The box then speaks of "the parcel's group"
            }
        }

        /// <summary>Picks residents to let in or, with a duration, to keep out.</summary>
        public async Task AddToListAsync(bool isBan, Func<ResidentPickerViewModel, Task<ResidentPickerResult?>> pick)
        {
            var options = s_durations.Select(static duration => new ResidentPickerOption(Guid.NewGuid(), duration.Name)).ToArray();
            var listed = (isBan ? BannedResidents : AllowedResidents).Select(static row => row.Id);
            var picker = _owner.CreateResidentPicker(new ResidentPickerRequest(
                isBan ? "Ban residents" : "Allow residents",
                isBan ? "The people you choose can't enter this parcel." : "The people you choose may enter this parcel when it is not open to everyone.",
                isBan ? "Ban" : "Allow")
            {
                Excluded = (isBan ? [_parcel.OwnerId] : listed.Append(_parcel.OwnerId)).ToHashSet(),
                OptionLabel = isBan ? "For how long" : string.Empty,
                Options = isBan ? options : [],
            });
            if (await pick(picker).ConfigureAwait(true) is not { Residents.Count: > 0 } picked)
            {
                return;
            }

            var hours = isBan && picked.Option is { } option ? s_durations[Array.IndexOf(options, option)].Hours : 0;
            var until = hours == 0 ? 0 : (int)TrueTime.UtcNow.AddHours(hours).ToUnixTimeSeconds();
            var ids = picked.Residents.Select(static resident => resident.AgentId).ToArray();
            await ChangeListsAsync(lists => lists.Add(ids, isBan, until), isBan ? $"{ids.Length} banned" : $"{ids.Length} allowed").ConfigureAwait(true);
        }

        public Task RemoveFromListAsync(bool isBan, IReadOnlyCollection<Guid> residents)
        {
            return residents.Count == 0
                ? Task.CompletedTask
                : ChangeListsAsync(lists => lists.Remove(residents, isBan), $"{residents.Count} removed");
        }

        private async Task ChangeListsAsync(Func<ParcelAccessLists, ParcelAccessLists> change, string done)
        {
            if (_owner.Client is not { } client || _isChangingLists)
            {
                return;
            }

            _isChangingLists = true;
            NotifyAccess();
            ErrorMessage = string.Empty;
            try
            {
                var token = _owner.SessionToken;
                var before = new ParcelAccessLists(
                    await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Access, cancellationToken: token).ConfigureAwait(true),
                    await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Ban, cancellationToken: token).ConfigureAwait(true));
                if (IsMissing(AllowedResidents, before.Allowed) || IsMissing(BannedResidents, before.Banned))
                {
                    // Sending this list would drop them for good
                    Status = "The lists have changed in the meantime. Nothing was sent; look again and repeat it.";
                }
                else
                {
                    var after = change(before);
                    if (CanManageAccess && after.Allowed.SequenceEqual(before.Allowed) == false)
                    {
                        await client.Parcels.UpdateAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Access, after.Allowed, cancellationToken: token).ConfigureAwait(true);
                    }

                    if (CanManageBans && after.Banned.SequenceEqual(before.Banned) == false)
                    {
                        await client.Parcels.UpdateAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Ban, after.Banned, cancellationToken: token).ConfigureAwait(true);
                    }

                    Status = $"Access lists sent: {done}.";
                }

                // What the grid has now, not what was sent
                await LoadAccessAsync(client, token).ConfigureAwait(true);
                DiagnosticsHub.Record("land-access", Status, new { _parcel.LocalId, allowed = AllowedResidents.Count, banned = BannedResidents.Count });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                Status = "The access lists could not be changed.";
                DiagnosticsHub.Record("land-access", Status, new { _parcel.LocalId, error = exception.Message });
            }
            finally
            {
                _isChangingLists = false;
                NotifyAccess();
            }
        }

        private static bool IsMissing(IEnumerable<LandAccessRow> shown, IReadOnlyList<ParcelAccessEntry> now)
        {
            var ids = now.Select(static entry => entry.Id).ToHashSet();
            return shown.Any(row => row.HasEnded == false && ids.Contains(row.Id) == false);
        }
    }
}

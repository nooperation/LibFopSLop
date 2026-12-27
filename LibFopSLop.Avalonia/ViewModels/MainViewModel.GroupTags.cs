using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Group tags that are put on by themselves in a region or on a parcel, and taken off again when leaving it.</summary>
    public sealed partial class MainViewModel
    {
        private (string Region, string Parcel)? _groupTagsCheckedAt;
        private bool _changesGroupTag;
        private bool _knowsActiveGroup;

        public event EventHandler? GroupTagPlacesRequested;

        public IReadOnlyList<GroupTagPlace> GroupTagPlaces =>
            [.. _settings.GroupTagPlaces.Where(place => place.AccountId == _selfId).OrderBy(static place => place.PlaceText, StringComparer.CurrentCultureIgnoreCase)];

        /// <summary>The region and parcel the user is on; null until both are known, or while a restriction hides them.</summary>
        public (string Region, string Parcel)? GroupTagPlaceHere =>
            RlvHidesLocation == false && FindTagPlace() is { } here ? here : null;

        public void RequestGroupTagPlaces() => GroupTagPlacesRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Wears a group's tag here by itself from now on; an empty id is no tag. It replaces what was set for the same place.</summary>
        public GroupTagPlace? SetGroupTagHere(Guid groupId, string groupName, bool wholeRegion)
        {
            if (GroupTagPlaceHere is not { } here)
            {
                AddSystemMessage("Where you are is not known, or a restriction hides it.", ChatMessageKind.System);
                return null;
            }

            var place = new GroupTagPlace(_selfId, groupId, groupName, here.Region, wholeRegion ? null : here.Parcel);
            _settings.GroupTagPlaces.RemoveAll(place.IsSamePlace);
            _settings.GroupTagPlaces.Add(place);
            _settings.Save();
            _groupTagsCheckedAt = null;
            AddSystemMessage($"{(groupId == Guid.Empty ? "No group tag" : $"The tag of {groupName}")} is worn by itself from now on: {place.PlaceText}.", ChatMessageKind.System);
            DiagnosticsHub.Record("group-tag", "Place added.", place);
            return place;
        }

        public void RemoveGroupTagPlace(GroupTagPlace place)
        {
            if (_settings.GroupTagPlaces.Remove(place))
            {
                _settings.Save();
                _groupTagsCheckedAt = null;
                DiagnosticsHub.Record("group-tag", "Place removed.", place);
            }
        }

        private void ForgetGroupTagPlace()
        {
            _groupTagsCheckedAt = null;
        }

        private (string Region, string Parcel)? FindTagPlace()
        {
            return IsConnected
                && _session.Client?.Regions.Current is { Name.Length: > 0 } region
                && CurrentParcel is { } parcel
                && _enteredParcel.Region == region.Handle
                ? (region.Name, string.IsNullOrWhiteSpace(parcel.Name) ? "Unnamed parcel" : parcel.Name.Trim())
                : null;
        }

        private void TickGroupTags()
        {
            if (_changesGroupTag
                || (_settings.GroupTagPlaces.Count == 0 && _settings.GroupTagLoans.Count == 0)
                || FindTagPlace() is not { } here
                || here == _groupTagsCheckedAt
                || _knowsActiveGroup == false)
            {
                return;
            }

            var place = GroupTagPlace.Find(_settings.GroupTagPlaces, _selfId, here.Region, here.Parcel);
            if (place is not null && place.GroupId != Guid.Empty && _groupMap.ContainsKey(place.GroupId) == false)
            {
                if (_groupMap.Count == 0)
                {
                    // The list of groups has not come yet
                    return;
                }

                // The user has left that group
                place = null;
            }

            _groupTagsCheckedAt = here;
            var before = _settings.GroupTagLoans.GetValueOrDefault(_selfId);
            var (loan, activate) = GroupTagLoan.Arrive(before, place, _activeGroupId);
            if (activate is { } groupId)
            {
                _ = ChangeGroupTagAsync(groupId, loan, isReturn: place is null);
            }
            else if (loan != before)
            {
                KeepGroupTagLoan(loan);
            }
        }

        private async Task ChangeGroupTagAsync(Guid groupId, GroupTagLoan? loan, bool isReturn)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            _changesGroupTag = true;
            try
            {
                // The one from before may be a group the user has left meanwhile
                if (groupId != Guid.Empty && _groupMap.ContainsKey(groupId) == false)
                {
                    KeepGroupTagLoan(loan);
                    return;
                }

                await client.Groups.ActivateAsync(groupId, _sessionLifetime.Token).ConfigureAwait(true);
                SetActiveGroup(groupId);
                KeepGroupTagLoan(loan);
                var name = groupId == Guid.Empty ? "No group tag" : $"The tag of {_groupMap[groupId].Name}";
                AddSystemMessage($"{name} is worn {(isReturn ? "again" : "here, as you set it")}.", ChatMessageKind.System);
                DiagnosticsHub.Record("group-tag", isReturn ? "Tag given back." : "Tag of the place worn.", new { groupId, loan });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A restriction may hold the tag. It is tried again at the next place
                DiagnosticsHub.Record("group-tag", "The tag could not be changed.", new { groupId, error = exception.Message });
            }
            catch (OperationCanceledException)
            {
                // Signed out
            }
            finally
            {
                _changesGroupTag = false;
            }
        }

        private void KeepGroupTagLoan(GroupTagLoan? loan)
        {
            if (loan is null)
            {
                _settings.GroupTagLoans.Remove(_selfId);
            }
            else
            {
                _settings.GroupTagLoans[_selfId] = loan;
            }

            _settings.Save();
        }
    }
}

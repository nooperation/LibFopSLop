using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One change for several of the user's groups.</summary>
    public sealed partial class MainViewModel
    {
        private const int NamedGroups = 12;

        public event EventHandler? AllNoticesRequested;

        /// <summary>Opens the list with the notices of all groups.</summary>
        public void RequestAllNotices() => AllNoticesRequested?.Invoke(this, EventArgs.Empty);

        private void RefreshGroupStatus(Guid groupId)
        {
            if (_groupMap.TryGetValue(groupId, out var group))
            {
                group.RefreshStatus();
            }
        }

        /// <summary>Whether the profile shows the group; null while the grid has not said.</summary>
        public bool? IsGroupInProfile(Guid groupId)
        {
            return IsConnected ? Client?.Groups.Memberships.FirstOrDefault(membership => membership.GroupId == groupId)?.ListInProfile : null;
        }

        /// <summary>Changes the notices, the place in the profile or both; null leaves one as it is.</summary>
        public async Task ChangeGroupsAsync(IReadOnlyList<GroupViewModel> groups, bool? acceptNotices, bool? listInProfile)
        {
            if (Client is not { } client)
            {
                return;
            }

            var changed = 0;
            try
            {
                foreach (var group in groups)
                {
                    // A group whose place in the profile is not known stays visible, as the grid has it for a new member
                    var isListed = IsGroupInProfile(group.GroupId) ?? true;
                    if ((acceptNotices ?? group.AcceptNotices) == group.AcceptNotices && (listInProfile ?? isListed) == isListed)
                    {
                        continue;
                    }

                    await client.Groups.SetAcceptNoticesAsync(group.GroupId, acceptNotices ?? group.AcceptNotices, listInProfile ?? isListed, SessionToken).ConfigureAwait(true);
                    changed++;
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }

            DiagnosticsHub.Record("groups", "Groups changed.", new { groups = groups.Count, changed, acceptNotices, listInProfile });
            Announcer.Announce(changed == 0 ? "Nothing to change." : $"Changed {changed} group{(changed == 1 ? string.Empty : "s")}.", AnnouncementPriority.Polite);
        }

        public async Task LeaveGroupsAsync(IReadOnlyList<GroupViewModel> groups)
        {
            if (Client is not { } client || ConfirmAsync is null || groups.Count == 0)
            {
                return;
            }

            var names = string.Join("\n", groups.Take(NamedGroups).Select(static group => group.Name));
            var more = groups.Count > NamedGroups ? $"\nand {groups.Count - NamedGroups} more" : string.Empty;
            if (await ConfirmAsync($"Leave {groups.Count} groups?", $"You will stop receiving their chat and notices. You can rejoin a group later only if it allows that.\n\n{names}{more}").ConfigureAwait(true) == false)
            {
                return;
            }

            var left = 0;
            foreach (var group in groups)
            {
                try
                {
                    await client.Groups.LeaveAsync(group.GroupId, SessionToken).ConfigureAwait(true);
                    if (_groupMap.Remove(group.GroupId))
                    {
                        Groups.Remove(group);
                    }

                    left++;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // The last owner cannot leave, for example; the others still can
                    AddSystemMessage($"You could not leave {group.Name}: {ErrorText.Describe(exception)}", ChatMessageKind.Notice);
                }
            }

            AddSystemMessage($"You left {left} of {groups.Count} groups.", ChatMessageKind.Notice);
            NotifyRosterSummaries();
        }
    }
}

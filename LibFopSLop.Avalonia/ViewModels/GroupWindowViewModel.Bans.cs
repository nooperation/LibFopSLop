using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record GroupBanRow(Guid AgentId, string Name, DateTimeOffset? Since)
    {
        public string SinceText => Since is { } since ? $"since {since.ToLocalTime():d}" : string.Empty;
        public string AccessibleName => $"{Name}, banned {SinceText}";
        public override string ToString() => AccessibleName;
    }

    /// <summary>The Ban list tab (LLPanelGroupBanListSubTab, LLPanelGroupBulkBan).</summary>
    public sealed partial class GroupWindowViewModel
    {
        /// <summary>GB_MAX_BANNED_AGENTS (llgroupmgr.h:54).</summary>
        private const int MostBans = 500;
        private const int MostBansAtOnce = 100;

        internal const string NoBanAccess = "Your roles in this group do not let you see or change its ban list.";

        private GroupBanRow? _selectedBan;
        private string _bansStatus = string.Empty;
        private bool _bansLoaded;

        public ObservableCollection<GroupBanRow> Bans { get; } = [];
        public AsyncRelayCommand LoadBansCommand { get; private set; } = null!;
        public AsyncRelayCommand RemoveBanCommand { get; private set; } = null!;
        public string BansStatus { get => _bansStatus; private set => SetProperty(ref _bansStatus, value); }
        public bool CanManageBans => IsMember && (MyPowers & GroupPowerCatalog.GroupBanAccess) != 0;
        public bool CanAddBan => CanManageBans && _bansLoaded && Bans.Count < MostBans;

        public GroupBanRow? SelectedBan
        {
            get => _selectedBan;
            set
            {
                if (SetProperty(ref _selectedBan, value))
                {
                    RemoveBanCommand.RaiseCanExecuteChanged();
                }
            }
        }

        private void CreateBanCommands()
        {
            LoadBansCommand = new AsyncRelayCommand(LoadBansAsync, () => CanManageBans, ReportError);
            RemoveBanCommand = new AsyncRelayCommand(RemoveBanAsync, () => CanManageBans && SelectedBan is not null, ReportError);
        }

        private void RaiseBanState()
        {
            OnPropertyChanged(nameof(CanManageBans));
            OnPropertyChanged(nameof(CanAddBan));
            LoadBansCommand.RaiseCanExecuteChanged();
            RemoveBanCommand.RaiseCanExecuteChanged();
            BansStatus = DescribeBans(CanManageBans, BansStatus, _bansLoaded ? Bans.Count : null);
        }

        /// <summary>The user counts as no member while the group loads, so the refusal is taken back afterwards.</summary>
        internal static string DescribeBans(bool canManage, string shown, int? count)
        {
            if (canManage == false)
            {
                return NoBanAccess;
            }

            if (shown != NoBanAccess)
            {
                return shown;
            }

            return count is { } bans ? CountBans(bans) : string.Empty;
        }

        private static string CountBans(int count) => $"{count} of at most {MostBans} residents are banned.";

        private async Task LoadBansAsync()
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            BansStatus = "Loading the ban list…";
            try
            {
                var bans = await client.Groups.GetBanListAsync(GroupId, _owner.SessionToken).ConfigureAwait(true);
                var names = await _owner.ResolveResidentNamesAsync([.. bans.Select(static ban => ban.AgentId)], _owner.SessionToken).ConfigureAwait(true);
                Bans.Clear();
                foreach (var row in bans
                    .Select(ban => new GroupBanRow(ban.AgentId, _owner.RlvNameFor(ban.AgentId, names.GetValueOrDefault(ban.AgentId) ?? "Unknown resident"), ban.BanDate))
                    .OrderBy(static row => row.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Bans.Add(row);
                }

                _bansLoaded = true;
                BansStatus = CountBans(Bans.Count);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                BansStatus = $"The ban list could not be read: {ErrorText.Describe(exception)}";
            }

            RaiseBanState();
        }

        public ResidentPickerViewModel? CreateBanPicker() => CanAddBan == false ? null : _owner.CreateResidentPicker(new ResidentPickerRequest(
            $"Ban people from {GroupName}",
            "They cannot join while they are banned. Members are removed from the group.",
            "Ban")
        {
            Excluded = Bans.Select(static ban => ban.AgentId).Append(_owner.SelfId).ToHashSet(),
            Maximum = Math.Min(MostBansAtOnce, MostBans - Bans.Count),
        });

        public async Task BanPeopleAsync(IReadOnlyList<ResidentPickerEntry> residents)
        {
            if (_owner.Client is not { } client)
            {
                return;
            }

            var problems = new List<string>();
            foreach (var resident in residents)
            {
                try
                {
                    var member = Members.FirstOrDefault(member => member.AgentId == resident.AgentId);
                    await _owner.BanFromGroupAsync(client, GroupId, resident.AgentId, isMember: member is not null).ConfigureAwait(true);
                    if (member is not null)
                    {
                        Members.Remove(member);
                        ApplyMemberFilter();
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    problems.Add($"{resident.Name}: {ErrorText.Describe(exception)}");
                }
            }

            await LoadBansAsync().ConfigureAwait(true);
            if (problems.Count > 0)
            {
                BansStatus = string.Join(" ", problems);
            }

            _owner.Announcer.Announce(BansStatus, AnnouncementPriority.Polite);
        }

        private async Task RemoveBanAsync()
        {
            if (_owner.Client is not { } client || SelectedBan is not { } ban)
            {
                return;
            }

            await client.Groups.SetBanAsync(GroupId, ban.AgentId, false, _owner.SessionToken).ConfigureAwait(true);
            await LoadBansAsync().ConfigureAwait(true);
            _owner.Announcer.Announce(Bans.Any(row => row.AgentId == ban.AgentId) ? $"{ban.Name} is still banned." : $"{ban.Name} may join again.", AnnouncementPriority.Polite);
        }
    }
}

using System.Collections.ObjectModel;
using System.Text;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One of the titles the user may wear in this group.</summary>
    public sealed record GroupTitleRow(Guid RoleId, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>The General tab for those who may change the group (LLPanelGroupGeneral::apply), and the user's own title.</summary>
    public sealed partial class GroupWindowViewModel
    {
        private const int LongestCharter = 1023;

        private GroupSettings? _groupSettings;
        private bool _isEditingInfo;
        private string _editCharter = string.Empty;
        private bool _editShowInSearch;
        private bool _editMature;
        private bool _editOpenEnrollment;
        private decimal? _editFee = 0;
        private Guid _editInsigniaId;
        private string _infoStatus = string.Empty;
        private GroupTitleRow? _selectedTitle;
        private Guid _wornTitle;

        public AsyncRelayCommand SaveInfoCommand { get; private set; } = null!;
        public RelayCommand EditInfoCommand { get; private set; } = null!;
        public RelayCommand CancelInfoCommand { get; private set; } = null!;

        public ObservableCollection<GroupTitleRow> Titles { get; } = [];
        public GroupTitleRow? SelectedTitle { get => _selectedTitle; set => SetProperty(ref _selectedTitle, value); }
        public bool HasTitles => Titles.Count > 1;

        public bool CanChangeIdentity => IsMember && (MyPowers & GroupPowerCatalog.ChangeIdentity) != 0;
        public bool CanChangeEnrollment => IsMember && (MyPowers & GroupPowerCatalog.MemberOptions) != 0;
        public bool CanEditInfo => IsEditingInfo == false && _groupSettings is not null && (CanChangeIdentity || CanChangeEnrollment);
        public bool IsNotEditingInfo => IsEditingInfo == false;

        public bool IsEditingInfo
        {
            get => _isEditingInfo;
            private set
            {
                if (SetProperty(ref _isEditingInfo, value))
                {
                    OnPropertyChanged(nameof(IsNotEditingInfo));
                    RaiseInfoState();
                }
            }
        }

        public string EditCharter { get => _editCharter; set => SetProperty(ref _editCharter, value ?? string.Empty); }
        public bool EditShowInSearch { get => _editShowInSearch; set => SetProperty(ref _editShowInSearch, value); }
        public bool EditMature { get => _editMature; set => SetProperty(ref _editMature, value); }
        public bool EditOpenEnrollment { get => _editOpenEnrollment; set => SetProperty(ref _editOpenEnrollment, value); }
        public decimal? EditFee { get => _editFee; set => SetProperty(ref _editFee, value); }
        public Guid EditInsigniaId { get => _editInsigniaId; set => SetProperty(ref _editInsigniaId, value); }
        public string InfoStatus { get => _infoStatus; private set => SetProperty(ref _infoStatus, value); }

        public bool HasUnsavedInfo => IsEditingInfo && _groupSettings is { } settings && EditedSettings(settings) != settings;

        private void CreateInfoCommands()
        {
            EditInfoCommand = new RelayCommand(BeginEditInfo, () => CanEditInfo);
            CancelInfoCommand = new RelayCommand(() => IsEditingInfo = false);
            SaveInfoCommand = new AsyncRelayCommand(SaveInfoAsync, () => IsEditingInfo, ReportError);
        }

        private void RaiseInfoState()
        {
            OnPropertyChanged(nameof(CanEditInfo));
            OnPropertyChanged(nameof(CanChangeIdentity));
            OnPropertyChanged(nameof(CanChangeEnrollment));
            EditInfoCommand.RaiseCanExecuteChanged();
            SaveInfoCommand.RaiseCanExecuteChanged();
        }

        private void BeginEditInfo()
        {
            if (_groupSettings is not { } settings)
            {
                return;
            }

            EditCharter = settings.Charter;
            EditShowInSearch = settings.ShowInSearch;
            EditMature = settings.MaturePublish;
            EditOpenEnrollment = settings.OpenEnrollment;
            EditFee = settings.EnrollmentFee;
            EditInsigniaId = settings.InsigniaId;
            InfoStatus = string.Empty;
            IsEditingInfo = true;
        }

        /// <summary>Only what the user's abilities cover is changed; the simulator takes the message as a whole.</summary>
        private GroupSettings EditedSettings(GroupSettings settings)
        {
            if (CanChangeIdentity)
            {
                settings = settings with { Charter = SameLines(EditCharter, settings.Charter) ? settings.Charter : EditCharter.ReplaceLineEndings("\n"), InsigniaId = EditInsigniaId, ShowInSearch = EditShowInSearch, MaturePublish = EditMature };
            }

            return CanChangeEnrollment
                ? settings with { OpenEnrollment = EditOpenEnrollment, EnrollmentFee = (int)Math.Clamp(EditFee ?? 0, 0, int.MaxValue) }
                : settings;
        }

        private static bool SameLines(string left, string right) => left.ReplaceLineEndings("\n") == right.ReplaceLineEndings("\n");

        private async Task SaveInfoAsync()
        {
            if (_owner.Client is not { } client || _groupSettings is not { } settings)
            {
                return;
            }

            var edited = EditedSettings(settings);
            if (edited == settings)
            {
                IsEditingInfo = false;
                return;
            }

            if (Encoding.UTF8.GetByteCount(edited.Charter) > LongestCharter)
            {
                InfoStatus = $"The charter may have {LongestCharter} characters. Accented letters and emoji count for more.";
                return;
            }

            InfoStatus = "Saving…";
            try
            {
                await client.Groups.UpdateSettingsAsync(GroupId, edited, _owner.SessionToken).ConfigureAwait(true);
                for (var attempt = 0; attempt < ConfirmReads; attempt++)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(attempt == 0 ? 300 : 1000), _owner.SessionToken).ConfigureAwait(true);
                    var read = (await client.Groups.GetProfileAsync(GroupId, _owner.SessionToken).ConfigureAwait(true)).Settings;
                    if (read == edited)
                    {
                        IsEditingInfo = false;
                        await LoadInfoAsync().ConfigureAwait(true);
                        InfoStatus = "The group's information is saved.";
                        _owner.Announcer.Announce(InfoStatus, AnnouncementPriority.Polite);
                        DiagnosticsHub.Record("group", "Group information saved.", new { group = GroupId, settings = edited });
                        return;
                    }
                }

                InfoStatus = "The group did not take all of the changes.";
                _owner.Announcer.Announce(InfoStatus, AnnouncementPriority.Assertive);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                InfoStatus = $"Not saved: {ErrorText.Describe(exception)}";
            }
        }

        private async Task LoadTitlesAsync(SecondLifeClient client, CancellationToken token)
        {
            Titles.Clear();
            SelectedTitle = null;
            if (IsMember)
            {
                try
                {
                    foreach (var title in await client.Groups.GetTitlesAsync(GroupId, token).ConfigureAwait(true))
                    {
                        var row = new GroupTitleRow(title.RoleId, title.Title.Length == 0 ? "(no title)" : title.Title);
                        Titles.Add(row);
                        if (title.Selected)
                        {
                            _wornTitle = row.RoleId;
                            SelectedTitle = row;
                            NoteWornTitle(row);
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    DiagnosticsHub.Record("group", "The titles could not be read.", new { group = GroupId, error = exception.Message });
                }
            }

            OnPropertyChanged(nameof(HasTitles));
        }

        private async Task SaveTitleAsync(SecondLifeClient client)
        {
            if (SelectedTitle is { } title && title.RoleId != _wornTitle)
            {
                await client.Groups.SelectTitleAsync(GroupId, title.RoleId, _owner.SessionToken).ConfigureAwait(true);
                _wornTitle = title.RoleId;
                NoteWornTitle(title);
            }
        }

        /// <summary>The title in the group's profile can be another one than the one worn; the official viewer leaves it out (llgroupmgr.cpp:1082).</summary>
        private void NoteWornTitle(GroupTitleRow title)
        {
            Membership = $"Your title: {title.Text}.";
        }
    }
}

using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The Roles tab: making, changing, copying and deleting roles (LLPanelGroupRolesSubTab).</summary>
    public sealed partial class GroupWindowViewModel
    {
        /// <summary>MAX_ROLES (roles_constants.h:31).</summary>
        private const int MostRoles = 10;
        private const int ConfirmReads = 6;

        private GroupRoleEditor? _selectedEditor;
        private string _roleEditorStatus = string.Empty;
        private bool _isSavingRole;
        private int _groupMemberCount;

        public ObservableCollection<GroupRoleEditor> RoleEditors { get; } = [];
        public ObservableCollection<string> RoleMemberNames { get; } = [];

        public AsyncRelayCommand SaveRoleCommand { get; private set; } = null!;
        public AsyncRelayCommand DeleteRoleCommand { get; private set; } = null!;
        public RelayCommand NewRoleCommand { get; private set; } = null!;
        public RelayCommand CopyRoleCommand { get; private set; } = null!;
        public RelayCommand RevertRoleCommand { get; private set; } = null!;

        public string RoleEditorStatus { get => _roleEditorStatus; private set => SetProperty(ref _roleEditorStatus, value); }
        public bool HasSelectedEditor => SelectedEditor is not null;
        public string RoleMembersTitle => $"Members with this role ({RoleMemberNames.Count})";

        public GroupRoleEditor? SelectedEditor
        {
            get => _selectedEditor;
            set
            {
                if (ReferenceEquals(_selectedEditor, value))
                {
                    return;
                }

                if (_selectedEditor is { } old)
                {
                    old.PropertyChanged -= OnEditorChanged;
                }

                SetProperty(ref _selectedEditor, value);
                if (value is not null)
                {
                    value.PropertyChanged += OnEditorChanged;
                }

                OnPropertyChanged(nameof(HasSelectedEditor));
                ShowRoleMembers();
                RaiseRoleCommands();
            }
        }

        /// <summary>What a closing window would lose, or null.</summary>
        public string? DescribeUnsaved()
        {
            var roles = RoleEditors.Where(static editor => editor.IsChanged).Select(static editor => editor.Name.Trim()).ToArray();
            return roles.Length > 0 ? $"The changes to the role{(roles.Length == 1 ? string.Empty : "s")} {string.Join(", ", roles)} are"
                : HasUnsavedInfo ? "The changes to the group's information are"
                : HasNoticeDraft ? "The notice you wrote was not sent and is" : null;
        }

        /// <summary>Whether something could be saved; a notice can only be sent.</summary>
        public bool HasUnsavedSettings => HasUnsavedInfo || RoleEditors.Any(static editor => editor.IsChanged);

        private bool HasNoticeDraft => CanSendNotices && (NoticeSubject.Trim().Length > 0 || NoticeBody.Trim().Length > 0);

        private void CreateRoleCommands()
        {
            SaveRoleCommand = new AsyncRelayCommand(SaveRoleAsync, () => _isSavingRole == false && SelectedEditor is { IsChanged: true }, ReportError);
            DeleteRoleCommand = new AsyncRelayCommand(DeleteRoleAsync, () => _isSavingRole == false && SelectedEditor is { CanDelete: true }, ReportError);
            NewRoleCommand = new RelayCommand(() => AddRole("New Role", string.Empty, string.Empty, 0), () => CanCreateRole);
            CopyRoleCommand = new RelayCommand(
                () => AddRole(CopyName(SelectedEditor!.Name.Trim()), SelectedEditor.Title, SelectedEditor.Description, SelectedEditor.Powers),
                () => CanCreateRole && SelectedEditor is { IsEveryone: false, IsOwnerRole: false });
            RevertRoleCommand = new RelayCommand(RevertRole, () => _isSavingRole == false && SelectedEditor is { IsChanged: true });
        }

        private bool CanCreateRole => IsMember && RoleEditors.Count is > 0 and < MostRoles && (MyPowers & GroupPowerCatalog.RoleCreate) != 0;

        internal static string CopyName(string name)
        {
            const string suffix = "(Copy)";
            while (name.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(name + suffix) > GroupRoleEditor.LongestName)
            {
                name = name[..^(name.Length > 1 && char.IsLowSurrogate(name[^1]) ? 2 : 1)];
            }

            return name.TrimEnd() + suffix;
        }

        private void AddRole(string name, string title, string description, ulong powers)
        {
            if ((MyPowers & GroupPowerCatalog.RoleChangeActions) == 0)
            {
                powers = 0;
            }

            var editor = new GroupRoleEditor(new SimGroupRole(Guid.Empty, name, title, description, powers, 0), isNew: true, isOwnerRole: false, MyPowers);
            RoleEditors.Add(editor);
            SelectedEditor = editor;
            RoleEditorStatus = "Not in the group yet: save the role.";
        }

        /// <summary>Shows the roles that were read. Changes to other roles that are not saved stay.</summary>
        private void RebuildRoleEditors(GroupRoleEditor? saved = null, Guid select = default)
        {
            var selected = SelectedEditor;
            var kept = RoleEditors.Where(editor => editor.IsChanged && ReferenceEquals(editor, saved) == false).ToArray();
            var selectedId = select != Guid.Empty ? select : selected is { IsNew: false } ? selected.Role.Id : Guid.Empty;
            var editors = Roles
                .OrderByDescending(role => role.Id == Guid.Empty)
                .ThenByDescending(role => role.Id == _ownerRoleId)
                .Select(role => kept.FirstOrDefault(editor => editor.IsNew == false && editor.Role.Id == role.Id)
                    ?? new GroupRoleEditor(
                        // The simulator counts nobody in Everyone
                        role.Id == Guid.Empty ? role.Role with { MemberCount = (uint)_groupMemberCount } : role.Role,
                        isNew: false,
                        role.Id == _ownerRoleId && _ownerRoleId != Guid.Empty,
                        MyPowers))
                .Concat(kept.Where(static editor => editor.IsNew))
                .ToArray();
            SelectedEditor = null;
            RoleEditors.Clear();
            foreach (var editor in editors)
            {
                RoleEditors.Add(editor);
            }

            SelectedEditor = selected is not null && editors.Contains(selected)
                ? selected
                : editors.FirstOrDefault(editor => editor.IsNew == false && editor.Role.Id == selectedId) ?? editors.FirstOrDefault();
            RaiseRoleCommands();
        }

        private void RevertRole()
        {
            if (SelectedEditor is not { } editor)
            {
                return;
            }

            RoleEditorStatus = string.Empty;
            if (editor.IsNew)
            {
                RoleEditors.Remove(editor);
                SelectedEditor = RoleEditors.FirstOrDefault();
                return;
            }

            var fresh = new GroupRoleEditor(editor.Role, isNew: false, editor.IsOwnerRole, MyPowers);
            RoleEditors[RoleEditors.IndexOf(editor)] = fresh;
            SelectedEditor = fresh;
        }

        /// <summary>For a closing window: saves every changed role and the group's information.</summary>
        public async Task<bool> SaveAllAsync()
        {
            foreach (var editor in RoleEditors.Where(static editor => editor.IsChanged).ToArray())
            {
                SelectedEditor = editor;
                await SaveRoleAsync().ConfigureAwait(true);
                if (RoleEditors.Contains(editor))
                {
                    return false;
                }
            }

            if (HasUnsavedInfo)
            {
                await SaveInfoAsync().ConfigureAwait(true);
            }

            // The window stays for a notice that is not sent, and asks about that the next time
            return HasUnsavedInfo == false && HasNoticeDraft == false;
        }

        private async Task SaveRoleAsync()
        {
            if (_owner.Client is not { } client || SelectedEditor is not { IsChanged: true } editor || _isSavingRole)
            {
                return;
            }

            var name = editor.Name.Trim();
            if (editor.FindProblem(RoleEditors.Where(other => ReferenceEquals(other, editor) == false).Select(static other => other.Name.Trim())) is { } problem)
            {
                RoleEditorStatus = problem;
                return;
            }

            if (editor.AddedDangers is { Count: > 0 } dangers
                && (_owner.ConfirmAsync is null || await _owner.ConfirmAsync(
                    "Give this ability?",
                    $"The role {name} gets: {string.Join("; ", dangers)}. Any member with this role can then give themselves and others almost all that an owner can do. Save it anyway?").ConfigureAwait(true) == false))
            {
                return;
            }

            _isSavingRole = true;
            RaiseRoleCommands();
            RoleEditorStatus = $"Saving {name}…";
            try
            {
                var id = editor.Role.Id;
                if (editor.IsNew)
                {
                    id = (await client.Groups.CreateRoleAsync(GroupId, name, editor.Description, editor.Title.Trim(), editor.Powers, _owner.SessionToken).ConfigureAwait(true)).Id;
                }
                else
                {
                    await client.Groups.UpdateRoleAsync(GroupId, id, name, editor.Description, editor.Title.Trim(), editor.Powers, editor.UpdateKind, _owner.SessionToken).ConfigureAwait(true);
                    if (await ReadUntilAsync(client, roles => roles.Any(role => role.Id == id && editor.Matches(role))).ConfigureAwait(true) == false)
                    {
                        RoleEditorStatus = $"The group did not take the changes to {name}.";
                        return;
                    }
                }

                await LoadRolesAsync().ConfigureAwait(true);
                RebuildRoleEditors(editor, id);
                RoleEditorStatus = $"{name} is saved.";
                _owner.Announcer.Announce(RoleEditorStatus, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("group", "Role saved.", new { group = GroupId, role = id, name, editor.Title, powers = $"0x{editor.Powers:X}", isNew = editor.IsNew });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                RoleEditorStatus = $"{name} is not saved: {ErrorText.Describe(exception)}";
                _owner.Announcer.Announce(RoleEditorStatus, AnnouncementPriority.Assertive);
            }
            finally
            {
                _isSavingRole = false;
                RaiseRoleCommands();
            }
        }

        private async Task DeleteRoleAsync()
        {
            if (_owner.Client is not { } client || SelectedEditor is not { CanDelete: true } editor)
            {
                return;
            }

            if (editor.IsNew)
            {
                RevertRole();
                return;
            }

            if (_owner.ConfirmAsync is null
                || await _owner.ConfirmAsync("Delete role?", $"Delete the role {editor.Role.Name}?{(editor.Role.MemberCount == 0 ? " Nobody has it." : $" The {editor.Role.MemberCount:N0} who have it stay in the group.")}").ConfigureAwait(true) == false)
            {
                return;
            }

            _isSavingRole = true;
            RaiseRoleCommands();
            try
            {
                await client.Groups.DeleteRoleAsync(GroupId, editor.Role.Id, _owner.SessionToken).ConfigureAwait(true);
                var isGone = await ReadUntilAsync(client, roles => roles.All(role => role.Id != editor.Role.Id)).ConfigureAwait(true);
                await LoadRolesAsync().ConfigureAwait(true);
                if (isGone)
                {
                    RebuildRoleEditors(editor);
                }

                RoleEditorStatus = isGone ? $"{editor.Role.Name} is deleted." : $"The group did not delete {editor.Role.Name}.";
                _owner.Announcer.Announce(RoleEditorStatus, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("group", "Role deletion.", new { group = GroupId, role = editor.Role.Id, isGone });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                RoleEditorStatus = $"{editor.Role.Name} is not deleted: {ErrorText.Describe(exception)}";
            }
            finally
            {
                _isSavingRole = false;
                RaiseRoleCommands();
            }
        }

        /// <summary>A role message has no answer, so the roles are read until they show the change.</summary>
        private async Task<bool> ReadUntilAsync(SecondLifeClient client, Func<IReadOnlyList<SimGroupRole>, bool> isDone)
        {
            for (var attempt = 0; attempt < ConfirmReads; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(attempt == 0 ? 300 : 1000), _owner.SessionToken).ConfigureAwait(true);
                if (isDone(await client.Groups.GetRolesAsync(GroupId, _owner.SessionToken).ConfigureAwait(true)))
                {
                    return true;
                }
            }

            return false;
        }

        private void ShowRoleMembers()
        {
            RoleMemberNames.Clear();
            if (SelectedEditor is { IsNew: false } editor)
            {
                foreach (var member in Members.Where(member => editor.IsEveryone || _roleMembers.Contains(new GroupRoleMember(editor.Role.Id, member.AgentId))))
                {
                    RoleMemberNames.Add(member.Name);
                }
            }

            OnPropertyChanged(nameof(RoleMembersTitle));
        }

        private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(GroupRoleEditor.IsChanged))
            {
                RaiseRoleCommands();
            }
        }

        private void RaiseRoleCommands()
        {
            SaveRoleCommand.RaiseCanExecuteChanged();
            DeleteRoleCommand.RaiseCanExecuteChanged();
            NewRoleCommand.RaiseCanExecuteChanged();
            CopyRoleCommand.RaiseCanExecuteChanged();
            RevertRoleCommand.RaiseCanExecuteChanged();
        }
    }
}

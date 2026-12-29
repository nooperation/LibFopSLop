using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One ability of the edited role with its check mark.</summary>
    public sealed class GroupAbilityOption(GroupAbility ability, bool isOn, bool isEnabled, Action<GroupAbilityOption> changed) : ObservableObject
    {
        private bool _isOn = isOn;
        private bool _isEnabled = isEnabled;

        public ulong Mask => ability.Mask;
        public string Name => ability.Name;

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (SetProperty(ref _isOn, value))
                {
                    changed(this);
                }
            }
        }

        public bool IsEnabled { get => _isEnabled; set => SetProperty(ref _isEnabled, value); }
    }

    public sealed record GroupAbilityGroup(string Name, IReadOnlyList<GroupAbilityOption> Abilities);

    /// <summary>
    /// A role with changes that are not sent yet. Who may change what follows LLPanelGroupRolesSubTab::handleRoleSelect
    /// (llpanelgrouproles.cpp:2243-2343): nobody edits the owner role's name and abilities, or the name of Everyone.
    /// </summary>
    public sealed class GroupRoleEditor : ObservableObject
    {
        public override string ToString() => AccessibleName;

        public const int LongestName = 20;
        public const int LongestDescription = 254;

        private const ulong GivenWithBan = GroupPowerCatalog.MemberEject | GroupPowerCatalog.RoleRemoveMember;
        private readonly bool _mayChangeAbilities;
        private string _name;
        private string _title;
        private string _description;
        private ulong _powers;

        public GroupRoleEditor(SimGroupRole role, bool isNew, bool isOwnerRole, ulong myPowers)
        {
            Role = role;
            IsNew = isNew;
            IsOwnerRole = isOwnerRole;
            _name = role.Name;
            _title = role.Title;
            _description = role.Description;
            _powers = role.Powers;
            var mayChangeText = isNew || (myPowers & GroupPowerCatalog.RoleProperties) != 0;
            _mayChangeAbilities = isOwnerRole == false && (myPowers & GroupPowerCatalog.RoleChangeActions) != 0;
            CanEditTitle = mayChangeText;
            CanEditName = mayChangeText && isOwnerRole == false && IsEveryone == false;
            CanEditDescription = mayChangeText && IsEveryone == false;
            CanEditVisibility = mayChangeText && isOwnerRole == false;
            CanDelete = isNew || (isOwnerRole == false && IsEveryone == false && (myPowers & GroupPowerCatalog.RoleDelete) != 0);
            AbilityGroups =
            [
                .. GroupPowerCatalog.Categories.Select(category => new GroupAbilityGroup(
                    category.Name,
                    [.. category.Abilities.Select(ability => new GroupAbilityOption(ability, (_powers & ability.Mask) != 0, _mayChangeAbilities, OnAbilityChanged))])),
            ];
            LockGivenWithBan();
        }

        public SimGroupRole Role { get; }
        public bool IsNew { get; }
        public bool IsOwnerRole { get; }
        public bool IsEveryone => IsNew == false && Role.Id == Guid.Empty;
        public bool CanEditName { get; }
        public bool CanEditTitle { get; }
        public bool CanEditDescription { get; }
        public bool CanEditVisibility { get; }
        public bool CanDelete { get; }
        public bool CanChangeAbilities => _mayChangeAbilities;
        public IReadOnlyList<GroupAbilityGroup> AbilityGroups { get; }

        public string Name { get => _name; set => Set(ref _name, value ?? string.Empty); }
        public string Title { get => _title; set => Set(ref _title, value ?? string.Empty); }
        public string Description { get => _description; set => Set(ref _description, value ?? string.Empty); }

        /// <summary>Includes the powers this list does not know, as the role had them.</summary>
        public ulong Powers => _powers;

        public bool MembersVisible
        {
            get => (_powers & GroupPowerCatalog.MembersVisible) != 0;
            set
            {
                if (value != MembersVisible)
                {
                    _powers ^= GroupPowerCatalog.MembersVisible;
                    OnPropertyChanged();
                    RaiseChanged();
                }
            }
        }

        public bool HasTextChange => Name.Trim() != Role.Name || Title.Trim() != Role.Title || Description != Role.Description;
        public bool HasPowerChange => _powers != Role.Powers;
        public bool IsChanged => IsNew || HasTextChange || HasPowerChange;

        public string ListName => $"{(Name.Trim().Length == 0 ? "(unnamed role)" : Name.Trim())}{(IsChanged ? " — not saved" : string.Empty)}";
        public string ListDetail => IsNew ? "New" : $"{Role.MemberCount:N0} member{(Role.MemberCount == 1 ? string.Empty : "s")}{(Role.Title.Length > 0 ? $", title {Role.Title}" : string.Empty)}";
        public string AccessibleName => $"{ListName}, {ListDetail}";

        public GroupsClient.GroupRoleUpdateKind UpdateKind => (HasTextChange, HasPowerChange) switch
        {
            (true, true) => GroupsClient.GroupRoleUpdateKind.DataAndPowers,
            (true, false) => GroupsClient.GroupRoleUpdateKind.Data,
            _ => GroupsClient.GroupRoleUpdateKind.Powers,
        };

        /// <summary>The abilities that let a member of the role give themselves more, when this change adds them.</summary>
        public IReadOnlyList<string> AddedDangers => GroupPowerCatalog.Describe(
            _powers & ~(IsNew ? 0 : Role.Powers) & (GroupPowerCatalog.RoleAssignMember | GroupPowerCatalog.RoleChangeActions));

        /// <summary>What keeps the role from being saved, or null.</summary>
        public string? FindProblem(IEnumerable<string> otherNames)
        {
            var name = Name.Trim();
            if (name.Length == 0 && IsEveryone == false)
            {
                return "The role needs a name.";
            }

            if (Encoding.UTF8.GetByteCount(name) > LongestName || Encoding.UTF8.GetByteCount(Title.Trim()) > LongestName)
            {
                return $"The name and the title may have {LongestName} characters each. Accented letters and emoji count for more.";
            }

            if (Encoding.UTF8.GetByteCount(Description) > LongestDescription)
            {
                return $"The description may have {LongestDescription} characters.";
            }

            return HasNameOf(name, otherNames) ? $"There is another role named {name}." : null;
        }

        public bool Matches(SimGroupRole role) =>
            role.Name == Name.Trim() && role.Title == Title.Trim() && role.Description == Description && role.Powers == _powers;

        private bool HasNameOf(string name, IEnumerable<string> otherNames) =>
            (IsNew || name != Role.Name) && otherNames.Contains(name, StringComparer.OrdinalIgnoreCase);

        private void OnAbilityChanged(GroupAbilityOption option)
        {
            _powers = option.IsOn ? _powers | option.Mask : _powers & ~option.Mask;
            if (option.Mask == GroupPowerCatalog.GroupBanAccess)
            {
                // Banning needs both others; they stay when it is taken away (llpanelgrouproles.cpp:2505-2513)
                if (option.IsOn)
                {
                    foreach (var given in Options().Where(static other => (other.Mask & GivenWithBan) != 0))
                    {
                        given.IsOn = true;
                    }
                }

                LockGivenWithBan();
            }

            RaiseChanged();
        }

        private IEnumerable<GroupAbilityOption> Options() => AbilityGroups.SelectMany(static group => group.Abilities);

        private void LockGivenWithBan()
        {
            var canBan = (_powers & GroupPowerCatalog.GroupBanAccess) != 0;
            foreach (var given in Options().Where(static option => (option.Mask & GivenWithBan) != 0))
            {
                given.IsEnabled = _mayChangeAbilities && canBan == false;
            }
        }

        private void Set(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        {
            if (SetProperty(ref field, value, name))
            {
                RaiseChanged();
            }
        }

        private void RaiseChanged()
        {
            OnPropertyChanged(nameof(IsChanged));
            OnPropertyChanged(nameof(ListName));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }
}

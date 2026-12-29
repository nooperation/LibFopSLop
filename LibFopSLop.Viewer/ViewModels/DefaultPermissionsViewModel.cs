using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The default permissions floater (floater_perms_default.xml): one editable row per content category.</summary>
    public sealed class DefaultPermissionsViewModel
    {
        private readonly MainViewModel? _owner;

        public DefaultPermissionsViewModel(MainViewModel? owner)
        {
            _owner = owner;
            Rows = Enum.GetValues<PermissionDefaultsCategory>()
                .Select(category => new DefaultPermissionsRow(category, owner?.GetPermissionDefaults(category) ?? PermissionDefaults.Official(category)))
                .ToArray();
        }

        public IReadOnlyList<DefaultPermissionsRow> Rows { get; }

        public DefaultPermissionsRow Row(PermissionDefaultsCategory category) => Rows[(int)category];

        /// <summary>OK: stores every row and sends the Objects row.</summary>
        public void Apply()
        {
            _owner?.SetPermissionDefaults(Rows.ToDictionary(row => row.Category, row => row.ToDefaults()));
        }
    }

    public sealed class DefaultPermissionsRow : ObservableObject
    {
        private bool _nextOwnerCopy;
        private bool _nextOwnerModify;
        private bool _nextOwnerTransfer;
        private bool _shareWithGroup;
        private bool _everyoneCopy;

        public DefaultPermissionsRow(PermissionDefaultsCategory category, PermissionDefaults defaults)
        {
            Category = category;
            // Settings are always copyable (LLSettingsVOBase adds PERM_COPY) and have no group or everyone boxes.
            _nextOwnerCopy = IsSettings || defaults.NextOwnerCopy;
            _nextOwnerModify = defaults.NextOwnerModify;
            _nextOwnerTransfer = defaults.NextOwnerTransfer;
            _shareWithGroup = IsSettings == false && defaults.ShareWithGroup;
            _everyoneCopy = IsSettings == false && defaults.EveryoneCopy;
        }

        public PermissionDefaultsCategory Category { get; }

        public string Label => Category.ToString();

        public bool IsSettings => Category == PermissionDefaultsCategory.Settings;

        public bool CanEditCopyAndSharing => IsSettings == false;

        public bool NextOwnerCopy { get => _nextOwnerCopy; set => SetProperty(ref _nextOwnerCopy, value); }

        public bool NextOwnerModify { get => _nextOwnerModify; set => SetProperty(ref _nextOwnerModify, value); }

        public bool NextOwnerTransfer { get => _nextOwnerTransfer; set => SetProperty(ref _nextOwnerTransfer, value); }

        public bool ShareWithGroup { get => _shareWithGroup; set => SetProperty(ref _shareWithGroup, value); }

        public bool EveryoneCopy { get => _everyoneCopy; set => SetProperty(ref _everyoneCopy, value); }

        public PermissionDefaults ToDefaults() => IsSettings
            ? new PermissionDefaults(false, NextOwnerModify, NextOwnerTransfer, false, false)
            : new PermissionDefaults(NextOwnerCopy, NextOwnerModify, NextOwnerTransfer, ShareWithGroup, EveryoneCopy);
    }
}

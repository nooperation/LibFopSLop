namespace LibFopSLop.Client
{
    /// <summary>The eight content kinds of LLFloaterPermsDefault (llfloaterperms.cpp:117-127), in the official order.</summary>
    public enum PermissionDefaultsCategory
    {
        Objects,
        Uploads,
        Scripts,
        Notecards,
        Gestures,
        Wearables,
        Settings,
        Materials,
    }

    /// <summary>
    /// One row of the default permissions floater: the next-owner copy/modify/transfer boxes plus share-with-group and
    /// allow-everyone-copy. The masks follow LLFloaterPerms::getGroupPerms/getEveryonePerms/getNextOwnerPerms
    /// (llfloaterperms.cpp:55-79).
    /// </summary>
    public sealed record PermissionDefaults(
        bool NextOwnerCopy,
        bool NextOwnerModify,
        bool NextOwnerTransfer,
        bool ShareWithGroup,
        bool EveryoneCopy)
    {
        private const uint Transfer = 0x2000;
        private const uint Modify = 0x4000;
        private const uint Copy = 0x8000;
        private const uint Move = 0x80000;

        /// <summary>PERM_MOVE plus the checked copy, modify and transfer bits.</summary>
        public uint NextOwnerMask =>
            Move | (NextOwnerCopy ? Copy : 0) | (NextOwnerModify ? Modify : 0) | (NextOwnerTransfer ? Transfer : 0);

        /// <summary>Copy, move and modify when shared with the group, otherwise none.</summary>
        public uint GroupMask => ShareWithGroup ? Copy | Move | Modify : 0;

        /// <summary>Copy when everyone may copy, otherwise none.</summary>
        public uint EveryoneMask => EveryoneCopy ? Copy : 0;

        /// <summary>
        /// The official settings.xml defaults (<c>&lt;Category&gt;NextOwnerCopy</c> and so on). Only transfer is on for
        /// objects, uploads, scripts and wearables; notecards and gestures also allow copy and modify; materials and
        /// settings allow modify and transfer. Settings have no copy, group or everyone controls.
        /// </summary>
        public static PermissionDefaults Official(PermissionDefaultsCategory category) => category switch
        {
            PermissionDefaultsCategory.Notecards or PermissionDefaultsCategory.Gestures => new(true, true, true, false, false),
            PermissionDefaultsCategory.Settings or PermissionDefaultsCategory.Materials => new(false, true, true, false, false),
            _ => new(false, false, true, false, false),
        };

        /// <summary>The upload request masks for this row.</summary>
        public AssetUploadPermissions ToUploadPermissions() =>
            new(unchecked((int)EveryoneMask), unchecked((int)GroupMask), unchecked((int)NextOwnerMask));
    }
}

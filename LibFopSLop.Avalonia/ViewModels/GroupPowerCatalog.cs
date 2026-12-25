namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One ability of a group role.</summary>
    public sealed record GroupAbility(ulong Mask, string Name);

    public sealed record GroupAbilityCategory(string Name, IReadOnlyList<GroupAbility> Abilities);

    /// <summary>The abilities of group roles, grouped and ordered as in the official viewer (role_actions.xml).</summary>
    public static class GroupPowerCatalog
    {
        public const ulong MemberInvite = 1UL << 1;
        public const ulong MemberEject = 1UL << 2;
        public const ulong MemberOptions = 1UL << 3;
        public const ulong RoleCreate = 1UL << 4;
        public const ulong RoleDelete = 1UL << 5;
        public const ulong RoleProperties = 1UL << 6;
        public const ulong RoleAssignMemberLimited = 1UL << 7;
        public const ulong RoleAssignMember = 1UL << 8;
        public const ulong RoleRemoveMember = 1UL << 9;
        public const ulong RoleChangeActions = 1UL << 10;
        public const ulong ChangeIdentity = 1UL << 11;

        /// <summary>GP_MEMBER_VISIBLE_IN_DIR: not an ability, but whether everyone may see who has the role.</summary>
        public const ulong NoticesSend = 1UL << 42;
        public const ulong MembersVisible = 1UL << 47;
        public const ulong GroupBanAccess = 1UL << 51;
        public const ulong PostLinks = 1UL << 52;

        public static IReadOnlyList<GroupAbilityCategory> Categories { get; } =
        [
            new("Membership",
            [
                new(1UL << 1, "Invite people to the group"),
                new(1UL << 2, "Eject members from the group"),
                new(1UL << 51, "Manage the group ban list"),
                new(1UL << 3, "Change open enrollment and enrollment fee"),
            ]),
            new("Roles",
            [
                new(1UL << 4, "Create roles"),
                new(1UL << 5, "Delete roles"),
                new(1UL << 6, "Change role names, titles, and descriptions"),
                new(1UL << 7, "Assign members to their own roles"),
                new(1UL << 8, "Assign members to any role"),
                new(1UL << 9, "Remove members from roles"),
                new(1UL << 10, "Change role abilities"),
            ]),
            new("Group identity",
            [
                new(1UL << 11, "Change group charter, insignia, and search listing"),
            ]),
            new("Land management",
            [
                new(1UL << 12, "Deed and buy land for the group"),
                new(1UL << 13, "Abandon group land"),
                new(1UL << 14, "Set group land for sale"),
                new(1UL << 15, "Subdivide and join parcels"),
            ]),
            new("Land identity",
            [
                new(1UL << 17, "Show group land in search and set category"),
                new(1UL << 18, "Change parcel name, description, and maturity"),
                new(1UL << 19, "Set landing point and teleport routing"),
            ]),
            new("Land settings",
            [
                new(1UL << 20, "Change parcel music and media"),
                new(1UL << 21, "Toggle edit terrain"),
                new(1UL << 22, "Change parcel options"),
                new(1UL << 46, "Change group environment"),
            ]),
            new("Land exceptions",
            [
                new(1UL << 23, "Always allow edit terrain"),
                new(1UL << 24, "Always allow flight"),
                new(1UL << 25, "Always allow object creation"),
                new(1UL << 26, "Ignore the landing point of group land"),
                new(1UL << 28, "Set home on group land"),
                new(1UL << 41, "Host events on group land"),
            ]),
            new("Land access",
            [
                new(1UL << 29, "Manage parcel access lists"),
                new(1UL << 30, "Manage parcel ban lists"),
                new(1UL << 31, "Manage parcel passes"),
                new(1UL << 32, "Eject and freeze avatars on group land"),
            ]),
            new("Land content",
            [
                new(1UL << 48, "Return group-owned objects"),
                new(1UL << 33, "Return group-set objects"),
                new(1UL << 34, "Return non-group objects"),
                new(1UL << 35, "Plant and move Linden trees"),
            ]),
            new("Objects",
            [
                new(1UL << 36, "Deed objects to the group"),
                new(1UL << 38, "Manipulate group-owned objects"),
                new(1UL << 39, "Set group-owned objects for sale"),
            ]),
            new("Money",
            [
                new(1UL << 40, "Pay group liabilities and receive dividends"),
            ]),
            new("Notices",
            [
                new(NoticesSend, "Send group notices"),
                new(1UL << 43, "Receive notices and view notice history"),
            ]),
            new("Chat",
            [
                new(1UL << 16, "Join group chat"),
                new(1UL << 27, "Use group voice chat"),
                new(1UL << 37, "Moderate group chat"),
                new(1UL << 52, "Post links in group chat"),
            ]),
            new("Experiences",
            [
                new(1UL << 49, "Administer group experiences"),
                new(1UL << 50, "Contribute scripts to group experiences"),
            ]),
        ];

        public static IReadOnlyList<string> Describe(ulong powers) =>
            [.. Categories.SelectMany(static category => category.Abilities).Where(ability => (powers & ability.Mask) != 0).Select(static ability => ability.Name)];
    }
}

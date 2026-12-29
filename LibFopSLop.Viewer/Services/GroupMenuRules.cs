namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What can be done with a group from its menu.</summary>
    public enum GroupAction
    {
        Separator,
        Info,
        Notices,
        Chat,
        VoiceCall,
        Activate,
        ClearActive,
        TagByPlace,
        Quiet,
        ReceiveNotices,
        ShowInProfile,
        CopyName,
        CopyUrl,
        CopyId,
        Leave,
    }

    /// <param name="CanCall">Whether voice is on and no call is running.</param>
    /// <param name="CanTagByPlace">Whether the place the user is in is known.</param>
    /// <param name="IsInProfile">Null while the grid has not said so.</param>
    public sealed record GroupMenuState(
        bool IsMember = true,
        bool IsActive = false,
        bool CanCall = false,
        bool CanTagByPlace = false,
        bool? IsInProfile = null);

    /// <summary>
    /// The entries of a group's menu, the same wherever a group is listed (menu_people_groups.xml and the group part of
    /// menu_conversation.xml, with this client's additions).
    /// </summary>
    public static class GroupMenuRules
    {
        public static IReadOnlyList<GroupAction> Plan(GroupMenuState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            var entries = new List<GroupAction> { GroupAction.Info };
            if (state.IsMember)
            {
                entries.Add(GroupAction.Notices);
                entries.Add(GroupAction.Chat);
                AddWhen(GroupAction.VoiceCall, state.CanCall);
                entries.Add(GroupAction.Separator);
                entries.Add(state.IsActive ? GroupAction.ClearActive : GroupAction.Activate);
                AddWhen(GroupAction.TagByPlace, state.CanTagByPlace);
                entries.Add(GroupAction.Separator);
                entries.Add(GroupAction.Quiet);
                entries.Add(GroupAction.ReceiveNotices);
                AddWhen(GroupAction.ShowInProfile, state.IsInProfile is not null);
            }

            entries.Add(GroupAction.Separator);
            entries.Add(GroupAction.CopyName);
            entries.Add(GroupAction.CopyUrl);
            entries.Add(GroupAction.CopyId);
            if (state.IsMember)
            {
                entries.Add(GroupAction.Separator);
                entries.Add(GroupAction.Leave);
            }

            return entries;

            void AddWhen(GroupAction action, bool condition)
            {
                if (condition)
                {
                    entries.Add(action);
                }
            }
        }

        public static string Label(GroupAction action)
        {
            return action switch
            {
                GroupAction.Info => "View Info",
                GroupAction.Notices => "Notices",
                GroupAction.Chat => "Chat",
                GroupAction.VoiceCall => "Voice call",
                GroupAction.Activate => "Activate",
                GroupAction.ClearActive => "Wear no group tag",
                GroupAction.TagByPlace => "Wear this tag by itself",
                GroupAction.Quiet => "Quiet chat",
                GroupAction.ReceiveNotices => "Receive notices",
                GroupAction.ShowInProfile => "Show in my profile",
                GroupAction.CopyName => "Copy name",
                GroupAction.CopyUrl => "Copy URL",
                GroupAction.CopyId => "Copy UUID",
                GroupAction.Leave => "Leave…",
                _ => string.Empty,
            };
        }
    }
}

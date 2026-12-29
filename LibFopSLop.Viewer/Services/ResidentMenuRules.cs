namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What can be done with a person from their menu.</summary>
    public enum ResidentAction
    {
        Separator,
        Profile,
        Message,
        VoiceCall,
        History,
        TeleportTo,
        OfferTeleport,
        RequestTeleport,
        ShowOnMap,
        ZoomIn,
        Give,
        Pay,
        InviteToGroup,
        AddFriend,
        RemoveFriend,
        Report,
        Block,
        BlockFor,
        Unblock,
        Freeze,
        Eject,
        CopyName,
        CopyUrl,
        CopyId,
        CopyMention,
    }

    /// <summary>What is known about the person when their menu opens.</summary>
    /// <param name="IsOnline">Whether a friend is online; of others it is not known.</param>
    /// <param name="IsInView">Whether their avatar is in the loaded scene.</param>
    /// <param name="CanModerate">Whether the land lets the user freeze and eject them.</param>
    /// <param name="CanReadHistory">False while an RLV restriction hides who they are.</param>
    public sealed record ResidentMenuState(
        bool IsSelf = false,
        bool IsFriend = false,
        bool IsOnline = false,
        bool SharesMap = false,
        bool IsBlocked = false,
        bool IsInView = false,
        bool CanMessage = true,
        bool CanCall = false,
        bool CanGive = true,
        bool CanPay = true,
        bool HasInviteGroups = false,
        bool CanModerate = false,
        bool CanReadHistory = true);

    public readonly record struct ResidentMenuEntry(ResidentAction Action, bool IsEnabled = true);

    /// <summary>
    /// The entries of a person's menu, the same wherever a person is listed (menu_people_nearby.xml, menu_conversation.xml and
    /// menu_avatar_icon.xml, with the enabling of llpanelpeoplemenus.cpp:155-318).
    /// </summary>
    public static class ResidentMenuRules
    {
        public static IReadOnlyList<ResidentMenuEntry> Plan(ResidentMenuState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            var entries = new List<ResidentMenuEntry> { new(ResidentAction.Profile) };
            if (state.IsSelf)
            {
                AddWhen(ResidentAction.ZoomIn, state.IsInView);
                AddCopies();
                return entries;
            }

            entries.Add(new(ResidentAction.Message, state.CanMessage));
            AddWhen(ResidentAction.VoiceCall, state.CanCall);
            AddWhen(ResidentAction.History, state.CanReadHistory);
            entries.Add(new(ResidentAction.Separator));

            // LLAvatarActions::canOfferTeleport (llavataractions.cpp:1214): not to a friend who is offline
            var isReachable = state.IsFriend == false || state.IsOnline;
            entries.Add(new(ResidentAction.TeleportTo, isReachable));
            entries.Add(new(ResidentAction.OfferTeleport, isReachable));
            entries.Add(new(ResidentAction.RequestTeleport, isReachable));
            AddWhen(ResidentAction.ShowOnMap, state.IsFriend && state.IsOnline && state.SharesMap);
            AddWhen(ResidentAction.ZoomIn, state.IsInView);
            entries.Add(new(ResidentAction.Separator));
            entries.Add(new(ResidentAction.Give, state.CanGive));
            entries.Add(new(ResidentAction.Pay, state.CanPay));
            AddWhen(ResidentAction.InviteToGroup, state.HasInviteGroups);
            entries.Add(new(state.IsFriend ? ResidentAction.RemoveFriend : ResidentAction.AddFriend));
            entries.Add(new(ResidentAction.Separator));
            entries.Add(new(ResidentAction.Report));
            if (state.IsBlocked)
            {
                entries.Add(new(ResidentAction.Unblock));
            }
            else
            {
                entries.Add(new(ResidentAction.Block));
                entries.Add(new(ResidentAction.BlockFor));
            }

            AddWhen(ResidentAction.Freeze, state.CanModerate);
            AddWhen(ResidentAction.Eject, state.CanModerate);
            AddCopies();
            return entries;

            void AddWhen(ResidentAction action, bool condition)
            {
                if (condition)
                {
                    entries.Add(new(action));
                }
            }

            void AddCopies()
            {
                entries.Add(new(ResidentAction.Separator));
                entries.Add(new(ResidentAction.CopyName));
                entries.Add(new(ResidentAction.CopyUrl));
                entries.Add(new(ResidentAction.CopyId));
                entries.Add(new(ResidentAction.CopyMention));
            }
        }

        public static string Label(ResidentAction action)
        {
            return action switch
            {
                ResidentAction.Profile => "View profile",
                ResidentAction.Message => "Send IM…",
                ResidentAction.VoiceCall => "Voice call",
                ResidentAction.History => "Saved chats with them…",
                ResidentAction.TeleportTo => "Teleport to…",
                ResidentAction.OfferTeleport => "Offer teleport",
                ResidentAction.RequestTeleport => "Request teleport",
                ResidentAction.ShowOnMap => "Show on map",
                ResidentAction.ZoomIn => "Zoom in",
                ResidentAction.Give => "Give item…",
                ResidentAction.Pay => "Pay…",
                ResidentAction.InviteToGroup => "Invite to group",
                ResidentAction.AddFriend => "Add friend…",
                ResidentAction.RemoveFriend => "Remove friend…",
                ResidentAction.Report => "Report abuse…",
                ResidentAction.Block => "Block",
                ResidentAction.BlockFor => "Block for a while",
                ResidentAction.Unblock => "Unblock",
                ResidentAction.Freeze => "Freeze…",
                ResidentAction.Eject => "Eject…",
                ResidentAction.CopyName => "Copy name",
                ResidentAction.CopyUrl => "Copy URL",
                ResidentAction.CopyId => "Copy UUID",
                ResidentAction.CopyMention => "Copy mention URI",
                _ => string.Empty,
            };
        }
    }
}

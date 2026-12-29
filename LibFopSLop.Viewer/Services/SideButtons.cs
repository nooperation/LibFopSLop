namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A button under the list of chats.</summary>
    public sealed record SideButton(string Id, string Name, bool IsUsual = true);

    /// <summary>The buttons the user can have under the list of chats. The main window has one with the same Tag for each.</summary>
    public static class SideButtons
    {
        public static IReadOnlyList<SideButton> All { get; } =
        [
            new("friends", "Friends"),
            new("groups", "Groups"),
            new("inventory", "Inventory"),
            new("map", "Map"),
            new("objects", "Objects"),
            new("profile", "My profile"),
            new("preferences", "Preferences"),
            new("attachments", "Attachments"),
            new("mutes", "Mute list"),
            new("chat-log", "Chat log"),
            new("teleports", "Teleports"),
            new("landmark", "Landmark"),
            new("bumps", "Bumps"),
            new("script-info", "Script info"),
            new("exceptions", "Exceptions"),
            new("outfits", "Outfits", IsUsual: false),
            new("gestures", "Gestures", IsUsual: false),
            new("snapshot", "Snapshot", IsUsual: false),
            new("search", "Search", IsUsual: false),
            new("notifications", "Notifications", IsUsual: false),
            new("notes", "Notes", IsUsual: false),
            new("camera", "Camera", IsUsual: false),
        ];

        /// <summary>
        /// The ids to show. The settings hold only what differs from usual ("-map", "+outfits"), so that a button that is
        /// new in a later version is seen.
        /// </summary>
        public static HashSet<string> Shown(IReadOnlyCollection<string> changes)
        {
            return [.. All.Where(button => button.IsUsual ? changes.Contains("-" + button.Id) == false : changes.Contains("+" + button.Id)).Select(static button => button.Id)];
        }

        /// <summary>The changes after showing or hiding one.</summary>
        public static List<string> Change(IReadOnlyCollection<string> changes, string id, bool show)
        {
            var shown = Shown(changes);
            if (show)
            {
                shown.Add(id);
            }
            else
            {
                shown.Remove(id);
            }

            return [.. All.Where(button => shown.Contains(button.Id) != button.IsUsual).Select(static button => (button.IsUsual ? "-" : "+") + button.Id)];
        }
    }
}

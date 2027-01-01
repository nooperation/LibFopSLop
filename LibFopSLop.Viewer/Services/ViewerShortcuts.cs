namespace LibFopSLop.Avalonia.Services
{
    public sealed record ViewerShortcut(string Section, string Keys, string Action);

    /// <summary>The single source of truth for the shortcut help window and documentation.</summary>
    public static class ViewerShortcuts
    {
        public static IReadOnlyList<ViewerShortcut> All { get; } =
        [
            new("Anywhere", "F1", "Open this keyboard shortcut list."),
            new("Anywhere", "Ctrl+K", "Quick switcher: go to a conversation, person, group or menu command by a few letters."),
            new("Anywhere", "Ctrl+I", "Open the inventory browser."),
            new("Anywhere", "Ctrl+M", "Open the world map."),
            new("Anywhere", "Ctrl+G", "Your gestures: play, activate, edit, make, rename and delete them."),
            new("Anywhere", "Ctrl+Shift+F", "Open the directory search window."),
            new("Anywhere", "Ctrl+Shift+S", "Take a snapshot."),
            new("Anywhere", "Ctrl+`", "Save a snapshot to disk at once."),
            new("Anywhere", "Ctrl+Shift+P", "Open your own profile."),
            new("Anywhere", "Ctrl+, / Ctrl+P", "Open preferences."),
            new("Anywhere", "Ctrl+D", "Disconnect; with objects selected in the world, duplicate them."),
            new("Anywhere", "Ctrl+Q", "Exit the viewer."),
            new("Anywhere", "Ctrl+F6 / Ctrl+Shift+F6", "Go to the next or the previous window of the viewer."),
            new("Anywhere", "Ctrl+Page Down / Ctrl+Page Up", "Go to the next or the previous tab. In windows other than the main one also Ctrl+Tab."),
            new("Anywhere", "Tab / Shift+Tab", "Move between controls and panels."),
            new("Anywhere", "Arrow keys", "Move through lists and read messages in the transcript."),
            new("Anywhere", "Page Up / Page Down", "Scroll the focused list."),
            new("Anywhere", "First letters", "In a list or a tree: go to the next row that begins with them."),
            new("Anywhere", "Enter", "In a list: do what a double-click on the row does."),
            new("Anywhere", "Shift+F10 / Menu key", "Open the menu of a right-click."),
            new("Anywhere", "Alt+Left / Alt+Right / Backspace", "In the single-folder view of the inventory: back, forward or up a folder."),
            new("Anywhere", "F2 / Delete / Ctrl+C, X, V", "In the inventory: rename, move to Trash (asks first), copy, cut and paste."),
            new("Anywhere", "Alt+underlined letter", "Open a menu item without a mouse."),
            new("Anywhere", "Escape", "Close a dialog without taking the destructive action."),

            new("Messages", "F8", "Move focus to the message box for the selected conversation."),
            new("Messages", "Ctrl+U", "Select the next conversation with unread messages."),
            new("Messages", "Ctrl+Tab / Ctrl+Shift+Tab", "Go to the next or the previous chat in the list."),
            new("Messages", "Enter", "Send the message in the message box."),
            new("Messages", "Ctrl+Enter", "Start a new line in the message box."),
            new("Messages", "Ctrl+Up / Ctrl+Down", "Bring back what you sent before."),
            new("Messages", "Up / Down", "In the messages, where Tab leads to the newest: the message before or after. Page Up, Page Down, Home and End go further."),
            new("Messages", "Enter", "On a message: its links, its sender and what else can be done. Ctrl+C copies it."),
            new("Messages", "Ctrl+F", "Show or focus the transcript find box for the selected conversation."),
            new("Messages", "Ctrl+Shift+C", "Copy the selected conversation transcript to the clipboard."),
            new("Messages", "Ctrl+Shift+T", "Open the chat you closed last again."),
            new("Messages", "Ctrl+Shift+M", "Silence the voice that reads messages aloud."),
            new("Messages", "/help", "Type in the message box to list text commands."),
            new("Messages", "/pos, /region, /balance, /who", "Ask the viewer for quick status information."),
            new("Messages", "/clear, /next, /close", "Clear the transcript, select the next unread conversation, or close the tab."),

            new("Moving in the world", "W S / Up Down", "Walk forwards and backwards. Tap twice and hold to run."),
            new("Moving in the world", "A D / Left Right", "Turn; add Shift to step sideways."),
            new("Moving in the world", "E / Page Up", "Jump, or rise while flying."),
            new("Moving in the world", "C / Page Down", "Crouch while held, or sink while flying."),
            new("Moving in the world", "Shift+C", "Stay crouched until pressed again."),
            new("Moving in the world", "F / Home", "Fly or stop flying."),
            new("Moving in the world", "Space", "Stop moving."),
            new("Moving in the world", "Ctrl+R", "Toggle always run."),
            new("Moving in the world", "Alt+Shift+S", "Sit down or stand up."),
            new("Moving in the world", "Alt+Shift+A", "Stop your avatar's animations."),
            new("Moving in the world", "Alt+Shift+T", "Touch the last touched object again."),
            new("Moving in the world", "Ctrl+Shift+H", "Teleport home."),
            new("Moving in the world", "Alt+R", "Answer the latest instant message in the chat bar of the world view."),
            new("Moving in the world", "Enter", "Open the chat bar in the world view; Escape goes back to the world."),

            new("Camera and view", "Alt+A D / Alt+Left Right", "Turn the camera around you."),
            new("Camera and view", "Alt+W S / Alt+Up Down", "Move the camera closer or further away."),
            new("Camera and view", "Ctrl+Alt+W S / Up Down", "Tilt the camera over or under."),
            new("Camera and view", "Ctrl+Alt+Shift+W A S D", "Slide the camera."),
            new("Camera and view", "Shift+Q / Shift+E", "Roll the camera; Ctrl+Shift+Q puts it straight."),
            new("Camera and view", "Escape", "Put the camera back, or leave mouselook or the free camera."),
            new("Camera and view", "M", "Mouselook: see through the eyes of your avatar."),
            new("Camera and view", "Alt+Shift+F", "Free camera that flies on its own."),
            new("Camera and view", "Ctrl+8 / Ctrl+9 / Ctrl+0", "Zoom out / restore the default view angle / zoom in."),
            new("Camera and view", "Alt+Shift+H", "Show or hide your HUD attachments."),
            new("Camera and view", "Ctrl+Shift+U", "Hide all controls, leaving only the world view; press again to bring them back."),
            new("Camera and view", "Ctrl+Alt+T", "Show transparent surfaces."),
            new("Camera and view", "Ctrl+Alt+Shift+P", "Show the borders of parcels."),
            new("Camera and view", "Ctrl+Alt+Shift+N", "Open the beacons window."),
            new("Camera and view", "Ctrl+Shift+R", "Show the world as a wire frame."),
            new("Camera and view", "Ctrl+Shift+O / Y / N / Z", "Sunrise, midday, sunset or midnight, only for you."),
            new("Camera and view", "Ctrl+Shift+X", "Go back to the shared environment."),

            new("Building", "Ctrl+B", "Turn the building tools on or off."),
            new("Building", "Ctrl+1 / Ctrl+2 / Ctrl+3", "Look / move / edit the selected objects."),
            new("Building", "Ctrl+E", "Open the editor for the selected objects."),
            new("Building", "H / Shift+H", "Focus the camera on the selection / zoom to it."),
            new("Building", "G", "Snap to the grid or not."),
            new("Building", "Ctrl+Shift+B", "Open the grid options."),
            new("Building", "Shift+G", "Use the selection as the grid."),
            new("Building", "Ctrl+Z / Ctrl+Y", "Undo or redo the selected objects' last edit."),
            new("Building", "Ctrl+D", "Duplicate the selected objects."),
            new("Building", "Ctrl+Delete", "Delete the selected objects (asks for confirmation)."),
            new("Building", "Ctrl+. / Ctrl+,", "While editing linked parts or faces, select the next or previous part or face; add Shift to include it."),
        ];

        /// <summary>The shortcuts under their headings, or only those with every word of <paramref name="search"/>; the ones the user changed come first.</summary>
        public static string Describe(string? search = null, IEnumerable<ViewerShortcut>? own = null)
        {
            var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var found = (own ?? []).Concat(All).Where(shortcut => words.All(word =>
                $"{shortcut.Section} {shortcut.Keys} {shortcut.Action}".Contains(word, StringComparison.OrdinalIgnoreCase)));
            var sections = found.GroupBy(static shortcut => shortcut.Section)
                .Select(static section => string.Join(Environment.NewLine, section.Select(static shortcut => $"{shortcut.Keys} — {shortcut.Action}").Prepend(section.Key.ToUpperInvariant())));
            return string.Join(Environment.NewLine + Environment.NewLine, sections);
        }
    }
}

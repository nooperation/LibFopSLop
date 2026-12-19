namespace LibFopSLop.Avalonia.Services
{
    public sealed record ViewerShortcut(string Keys, string Action);

    /// <summary>The single source of truth for the shortcut help window and documentation.</summary>
    public static class ViewerShortcuts
    {
        public static IReadOnlyList<ViewerShortcut> All { get; } =
        [
            new("F1", "Open this keyboard shortcut list."),
            new("F8", "Move focus to the message box for the selected conversation."),
            new("Ctrl+U", "Select the next conversation with unread messages."),
            new("Ctrl+D", "Duplicate the selected objects; disconnect when nothing is selected."),
            new("Ctrl+Z / Ctrl+Y", "Undo or redo the selected objects' last edit."),
            new("Ctrl+Delete", "Delete the selected objects (asks for confirmation)."),
            new("Ctrl+E", "Open the editor for the selected objects."),
            new("H / Shift+H", "Focus the camera on the selection / zoom to it."),
            new("Ctrl+8 / Ctrl+9 / Ctrl+0", "Zoom out / restore the default view angle / zoom in."),
            new("Ctrl+Q", "Exit the viewer."),
            new("Ctrl+Shift+C", "Copy the selected conversation transcript to the clipboard."),
            new("Ctrl+F", "Show or focus the transcript find box for the selected conversation."),
            new("Ctrl+Shift+F", "Open the directory search window."),
            new("Ctrl+, / Ctrl+P", "Open preferences."),
            new("Ctrl+I", "Open the inventory browser."),
            new("Ctrl+M", "Open the world map."),
            new("Ctrl+Shift+P", "Open your own profile."),
            new("Ctrl+Shift+H", "Teleport home."),
            new("Alt+Shift+S", "Sit down or stand up."),
            new("Alt+Shift+A", "Stop your avatar's animations."),
            new("Alt+Shift+H", "Show or hide your HUD attachments."),
            new("Ctrl+Shift+U", "Hide all controls, leaving only the world view; press again to bring them back."),
            new("Ctrl+. / Ctrl+,", "While editing linked parts or faces, select the next or previous part or face; add Shift to include it."),
            new("Ctrl+R", "Toggle always run."),
            new("Enter", "Send the message in the message box."),
            new("Tab / Shift+Tab", "Move between controls and panels."),
            new("Arrow keys", "Move through lists and read messages in the transcript."),
            new("Page Up / Page Down", "Scroll the focused list."),
            new("Alt+underlined letter", "Open a menu item without a mouse."),
            new("Escape", "Close a dialog without taking the destructive action."),
            new("/help", "Type in the message box to list text commands."),
            new("/pos, /region, /balance, /who", "Ask the viewer for quick status information."),
            new("/clear, /next, /close", "Clear the transcript, select the next unread conversation, or close the tab."),
        ];
    }
}

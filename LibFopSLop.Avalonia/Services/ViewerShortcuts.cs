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
            new("Ctrl+D", "Disconnect from Second Life."),
            new("Ctrl+Shift+C", "Copy the selected conversation transcript to the clipboard."),
            new("Ctrl+F", "Show or focus the transcript find box for the selected conversation."),
            new("Ctrl+Shift+F", "Open the directory search window."),
            new("Ctrl+,", "Open preferences."),
            new("Ctrl+I", "Open the inventory browser."),
            new("Ctrl+M", "Open the world map."),
            new("Ctrl+Shift+P", "Open your own profile."),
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

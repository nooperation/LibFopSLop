using Avalonia.Input;

namespace LibFopSLop.Avalonia.Input
{
    /// <summary>
    /// Something a key does. A held key (walking, turning…) works together with whatever modifiers the camera uses, so it is one
    /// key; a command is a whole chord. A command of the main menu may have no usual key.
    /// </summary>
    public sealed record KeyAction(string Id, string Section, string Name, KeyChord? Usual, bool IsHeld = false);

    /// <summary>The keys that can be changed. The arrow keys, Page Up, Page Down and Home always do what they usually do.</summary>
    public static class KeyActions
    {
        public const string MenuPrefix = "menu:";
        private const string Moving = "Moving";
        private const string World = "In the world view";
        private const string Anywhere = "Anywhere";
        private const string Building = "Building";
        private const KeyModifiers Ctrl = KeyModifiers.Control;
        private const KeyModifiers Alt = KeyModifiers.Alt;
        private const KeyModifiers Shift = KeyModifiers.Shift;

        public static IReadOnlyList<KeyAction> All { get; } =
        [
            Held("forward", "Walk forwards", Key.W),
            Held("backward", "Walk backwards", Key.S),
            Held("left", "Turn left; step left with Shift", Key.A),
            Held("right", "Turn right; step right with Shift", Key.D),
            Held("jump", "Jump, or rise while flying", Key.E),
            Held("crouch", "Crouch, or sink while flying", Key.C),
            Held("fly", "Fly or stop flying", Key.F),
            Held("stop", "Stop moving", Key.Space),
            Held("roll", "Roll the camera, with Shift", Key.Q),

            new("mouselook", World, "Mouselook", new(Key.M)),
            new("flycam", World, "Free camera", new(Key.F, Alt | Shift)),
            new("leave-flycam", World, "Leave the free camera", new(Key.Z)),
            new("reply", World, "Answer the latest instant message", new(Key.R, Alt)),
            new("sit", World, "Sit down or stand up", new(Key.S, Alt | Shift)),
            new("run", World, "Always run", new(Key.R, Ctrl)),
            new("stop-animations", World, "Stop my animations", new(Key.A, Alt | Shift)),
            new("touch-again", World, "Touch the last object again", new(Key.T, Alt | Shift)),
            new("home", World, "Teleport home", new(Key.H, Ctrl | Shift)),
            new("hide-controls", World, "Hide all controls", new(Key.U, Ctrl | Shift)),
            new("huds", World, "Show or hide HUDs", new(Key.H, Alt | Shift)),
            new("zoom-out", World, "Wider view angle", new(Key.D8, Ctrl)),
            new("zoom-reset", World, "Usual view angle", new(Key.D9, Ctrl)),
            new("zoom-in", World, "Narrower view angle", new(Key.D0, Ctrl)),
            new("sunrise", World, "Sunrise", new(Key.O, Ctrl | Shift)),
            new("midday", World, "Midday", new(Key.Y, Ctrl | Shift)),
            new("sunset", World, "Sunset", new(Key.N, Ctrl | Shift)),
            new("midnight", World, "Midnight", new(Key.Z, Ctrl | Shift)),
            new("shared-environment", World, "Shared environment", new(Key.X, Ctrl | Shift)),
            new("transparent", World, "Show transparent surfaces", new(Key.T, Ctrl | Alt)),
            new("property-lines", World, "Show the borders of parcels", new(Key.P, Ctrl | Alt | Shift)),
            new("wireframe", World, "Wire frame", new(Key.R, Ctrl | Shift)),

            new("quick-switcher", Anywhere, "Quick switcher", new(Key.K, Ctrl)),
            new("inventory", Anywhere, "Inventory", new(Key.I, Ctrl)),
            new("map", Anywhere, "Map", new(Key.M, Ctrl)),
            new("gestures", Anywhere, "Gestures", new(Key.G, Ctrl)),
            new("search", Anywhere, "Search directory", new(Key.F, Ctrl | Shift)),
            new("profile", Anywhere, "My profile", new(Key.P, Ctrl | Shift)),
            new("preferences", Anywhere, "Preferences", new(Key.P, Ctrl)),
            new("beacons", Anywhere, "Beacons", new(Key.N, Ctrl | Alt | Shift)),
            new("snapshot", Anywhere, "Snapshot", new(Key.S, Ctrl | Shift)),
            new("snapshot-to-disk", Anywhere, "Snapshot to disk", new(Key.OemTilde, Ctrl)),
            new("message-box", Anywhere, "Go to the message box", new(Key.F8)),
            new("next-unread", Anywhere, "Next unread conversation", new(Key.U, Ctrl)),
            new("next-chat", Anywhere, "Next chat in the list", new(Key.Tab, Ctrl)),
            new("previous-chat", Anywhere, "Previous chat in the list", new(Key.Tab, Ctrl | Shift)),
            new("find", Anywhere, "Find in the transcript", new(Key.F, Ctrl)),
            new("copy-transcript", Anywhere, "Copy the transcript", new(Key.C, Ctrl | Shift)),
            new("reopen-chat", Anywhere, "Reopen the last closed chat", new(Key.T, Ctrl | Shift)),
            new("stop-talking", Anywhere, "Stop reading aloud", new(Key.M, Ctrl | Shift)),
            new("exit", Anywhere, "Exit", new(Key.Q, Ctrl)),

            new("build", Building, "Building tools on or off", new(Key.B, Ctrl)),
            new("tool-look", Building, "Look", new(Key.D1, Ctrl)),
            new("tool-move", Building, "Move the selected objects", new(Key.D2, Ctrl)),
            new("tool-edit", Building, "Edit the selected objects", new(Key.D3, Ctrl)),
            new("focus-selection", Building, "Camera to the selection", new(Key.H)),
            new("frame-selection", Building, "Zoom to the selection", new(Key.H, Shift)),
            new("snap", Building, "Snap to the grid", new(Key.G)),
            new("grid-options", Building, "Grid options", new(Key.B, Ctrl | Shift)),
            new("grid-from-selection", Building, "Use the selection as the grid", new(Key.G, Shift)),
        ];

        /// <summary>Walking on a French keyboard, where Z and Q are at the places of W and A.</summary>
        public static IReadOnlyDictionary<string, KeyChord> French { get; } = new Dictionary<string, KeyChord>
        {
            ["forward"] = new(Key.Z),
            ["left"] = new(Key.Q),
            ["roll"] = new(Key.A),
            ["leave-flycam"] = new(Key.W),
        };

        private static KeyAction Held(string id, string name, Key key) => new(id, Moving, name, new KeyChord(key), IsHeld: true);
    }
}

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Other words for the commands of the main menu, for the quick switcher: what other programs call them, or what somebody
/// types who does not know the name used here.
/// </summary>
public static class CommandWords
{
    /// <summary>By the text of the menu entry, without its access key and dots, or by the name of the setting in the world view.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> ByCommand = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // File
        ["Disconnect"] = ["log out", "logout", "sign out"],
        ["Exit"] = ["quit", "close the program"],
        ["Upload asset"] = ["upload texture", "upload picture", "upload sound"],
        ["Upload multiple files"] = ["bulk upload"],
        ["Upload mesh model"] = ["import collada", "dae"],
        ["Try a model"] = ["local mesh"],
        ["Build objects from a file"] = ["import object"],
        ["Save settings to a file"] = ["backup", "export settings"],
        ["Load settings from a file"] = ["restore", "import settings"],
        ["Keep everything beside the program"] = ["portable"],
        ["Film"] = ["video", "record", "machinima"],
        ["Snapshot"] = ["photo", "picture", "screenshot"],
        ["Snapshot to disk"] = ["photo", "screenshot"],
        // View
        ["Inventory browser"] = ["my items"],
        ["Find objects"] = ["area search", "nearby objects"],
        ["Attachments"] = ["worn items"],
        ["Map"] = ["world map"],
        ["Display name"] = ["change name", "rename"],
        ["Kept messages"] = ["bookmarks", "starred messages", "saved messages"],
        ["Read saved chats"] = ["chat history", "chat log", "transcripts"],
        ["Search saved chat"] = ["chat history", "chat log"],
        ["What is this ID?"] = ["uuid", "key"],
        ["Search directory"] = ["find people", "find groups", "find places", "events", "classifieds"],
        ["Hidden objects"] = ["derender", "blacklist"],
        ["Nearby sounds"] = ["sound explorer"],
        ["Mute list"] = ["block list", "blocked", "ignored"],
        ["Script debug"] = ["script errors", "script warnings"],
        ["Beacons"] = ["highlights"],
        ["Chats and buttons at the left"] = ["left panel", "sidebar"],
        ["Map and people at the right"] = ["radar", "minimap", "right panel", "nearby people"],
        ["Less motion"] = ["freeze", "particles off"],
        ["Lite mode (weak computers)"] = ["low graphics", "faster"],
        ["Ultra-lite mode (old computers)"] = ["low graphics", "faster", "potato"],
        ["HUD-only world view"] = ["text only", "no 3d"],
        ["Performance"] = ["fps", "auto tune", "improve speed"],
        ["Statistics"] = ["fps", "ping", "bandwidth"],
        ["Lag meter"] = ["fps", "ping"],
        ["Heavy objects"] = ["texture memory", "vram"],
        ["Read messages aloud"] = ["text to speech", "tts"],
        ["Preferences"] = ["settings", "options"],
        // Avatar
        ["Detach all"] = ["undress", "take everything off"],
        ["Outfits"] = ["appearance", "wardrobe", "clothes"],
        ["Animation overrider"] = ["ao", "stands", "walk animation"],
        ["Playing animations"] = ["animation explorer", "stop dancing"],
        ["Restart everyone's animations"] = ["resync", "sync dance"],
        ["Pose an avatar"] = ["poser"],
        ["Notices of all groups"] = ["group notices"],
        ["Turn to the nearest person"] = ["face person"],
        ["Hide all controls"] = ["hide ui", "hide interface"],
        ["Away from keyboard"] = ["afk"],
        ["Do Not Disturb"] = ["busy", "dnd", "unavailable"],
        ["Show HUD attachments"] = ["hide huds"],
        // World
        ["Teleport home"] = ["go home", "tp home"],
        ["Teleport back"] = ["tp back"],
        ["Copy a link to this place"] = ["slurl", "location"],
        ["Close all script windows"] = ["script dialogs", "blue menus"],
        ["Release keys"] = ["controls", "stuck"],
        ["About land"] = ["parcel", "ban list"],
        ["Region details"] = ["estate", "sim"],
        ["Region watch"] = ["region tracker", "region status"],
        ["Use the shared environment"] = ["windlight", "region sky"],
        ["Midday"] = ["noon", "windlight"],
        ["My environments"] = ["windlight", "eep", "sky presets", "water presets"],
        ["Personal lighting"] = ["windlight", "photo tools", "sun position"],
        ["Who was here"] = ["visitors", "radar history"],
        ["Recent people"] = ["met"],
        ["My stations"] = ["radio", "music stream"],
        ["Payments"] = ["transactions", "money", "linden dollars"],
        ["My land"] = ["land holdings"],
        ["Grid options"] = ["snap", "ruler"],
        // World view
        ["3D quality preset"] = ["shadows", "graphics", "textures"],
        ["World draw distance"] = ["view distance", "far"],
        ["3D frame rate cap"] = ["fps", "limit"],
        ["3D render resolution"] = ["scale", "blurry"],
        ["Environment time"] = ["windlight", "sun", "daylight"],
        // Help
        ["Keyboard shortcuts"] = ["hotkeys", "help"],
        ["Change keys"] = ["key bindings", "controls", "hotkeys"],
        ["Grid status"] = ["outage", "maintenance"],
        ["About FopSLop Viewer"] = ["version"],
    };

    public static IReadOnlyList<string> For(string command) => ByCommand.TryGetValue(command, out var words) ? words : [];
}

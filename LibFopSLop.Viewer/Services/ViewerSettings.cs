using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Services
{
    public enum ViewerTheme
    {
        System,
        Light,
        Dark,
        HighContrast,
        Custom,
    }

    /// <summary>Which new chat lines appear for a moment over the world view.</summary>
    public enum WorldChatLineChoice
    {
        None,
        Nearby,
        NearbyAndMessages,
        Everything,
    }

    public enum ViewerNameFormat
    {
        Legacy,
        DisplayNameWithUsername,
        DisplayNameOnly,
    }

    /// <summary>Everything the viewer remembers between runs.</summary>
    public sealed class ViewerSettings
    {
        internal static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            // Hand-written diagnostics/test settings files may use PascalCase; accept either spelling
            // while Save keeps writing the camelCase form.
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
            TypeInfoResolver = OwnFileTypes.Resolver,
        };

        // Account
        public string AccountName { get; set; } = string.Empty;
        public string StartLocation { get; set; } = "last";
        public bool RememberAccount { get; set; } = true;
        public bool RememberPassword { get; set; }
        public string? ProtectedPassword { get; set; }

        /// <summary>The accounts the sign-in form offers, the last used first.</summary>
        public List<SavedAccount> SavedAccounts { get; set; } = [];

        /// <summary>Per account, the protected proof that lets a sign-in skip the authenticator code for 30 days.</summary>
        public Dictionary<string, string> ProtectedMultifactorHashes { get; set; } = new(StringComparer.Ordinal);

        // Appearance
        public ViewerTheme Theme { get; set; } = ViewerTheme.System;

        /// <summary>Per-theme colour sets. A theme selected in Preferences applies its own palette.</summary>
        public ViewerColorPalette LightColors { get; set; } = ViewerColorPalette.CreateLight();
        public ViewerColorPalette DarkColors { get; set; } = ViewerColorPalette.CreateDark();
        public ViewerColorPalette HighContrastColors { get; set; } = ViewerColorPalette.CreateHighContrast();
        public ViewerColorPalette CustomColors { get; set; } = ViewerColorPalette.CreateCustom();
        public ViewerNameFormat NameFormat { get; set; } = ViewerNameFormat.DisplayNameWithUsername;

        /// <summary>The size of all text, 1 for 100 %; 0 for the one chosen in Windows.</summary>
        public double UiScale { get; set; }

        /// <summary>Groups whose chat opens no conversation and counts, sounds and flashes for nothing.</summary>
        public List<Guid> QuietGroups { get; set; } = [];

        /// <summary>Groups that are quiet until a time.</summary>
        public Dictionary<Guid, DateTimeOffset> PausedGroups { get; set; } = [];

        /// <summary>The language scripts are told with llGetAgentLanguage. Empty is that of the computer.</summary>
        public string ScriptLanguage { get; set; } = string.Empty;

        /// <summary>LanguageIsPublic (settings.xml:4284): whether scripts are told the language at all.</summary>
        public bool ScriptLanguageIsPublic { get; set; } = true;

        /// <summary>ExternalEditor (settings.xml:14190): the command that opens a script file, with %s for the file. Empty is Windows' choice.</summary>
        public string ExternalEditor { get; set; } = string.Empty;

        /// <summary>ExternalWebsocketSyncPort (settings.xml): where Visual Studio Code finds the viewer on this computer.</summary>
        public int EditorLinkPort { get; set; } = EditorLink.EditorLinkServer.DefaultPort;

        /// <summary>What each account sat on last.</summary>
        public List<LastSeat> LastSeats { get; set; } = [];

        /// <summary>The timers that run (/timer).</summary>
        public List<TimerReminder> Timers { get; set; } = [];

        /// <summary>Where each account wears which group tag by itself.</summary>
        public List<GroupTagPlace> GroupTagPlaces { get; set; } = [];

        /// <summary>The accounts that wear a tag because of the place they are at, with the tag from before.</summary>
        public Dictionary<Guid, GroupTagLoan> GroupTagLoans { get; set; } = [];

        /// <summary>The places with settings of their own.</summary>
        public List<PlaceSettings> PlaceSettings { get; set; } = [];

        /// <summary>The settings that are in force because of the place, with the values from before.</summary>
        public Dictionary<PlaceSetting, PlaceLoan> PlaceLoans { get; set; } = [];

        /// <summary>When each account was last signed in here, for the inventory search "Since I last signed out".</summary>
        public Dictionary<Guid, DateTimeOffset> LastSignedOut { get; set; } = [];

        /// <summary>The accounts that were flying when they signed out (FlyingAtExit), so that they do not fall when they come back.</summary>
        public HashSet<Guid> SignedOutFlying { get; set; } = [];

        /// <summary>The chats each account keeps at the top of its list.</summary>
        public List<PinnedChat> PinnedChats { get; set; } = [];

        /// <summary>Opens the chats of the last session again at sign-in.</summary>
        public bool ReopenChats { get; set; }

        /// <summary>The chats each account has open, noted only while <see cref="ReopenChats"/> is on.</summary>
        public List<PinnedChat> OpenChats { get; set; } = [];

        /// <summary>Keeps what was typed and not sent for the next session.</summary>
        public bool KeepDrafts { get; set; }

        /// <summary>The unsent texts, only while <see cref="KeepDrafts"/> is on.</summary>
        public List<ChatDraft> ChatDrafts { get; set; } = [];

        /// <summary>How objects made with Build start out.</summary>
        public NewObjectDefaults NewObjects { get; set; } = new();

        /// <summary>Whether a chat in its own window stays above the windows of other programs.</summary>
        public bool ChatWindowsOnTop { get; set; }

        /// <summary>How solid chat windows are while they are not in use, in percent; 100 is solid.</summary>
        public int ChatWindowSolidity { get; set; } = 100;

        /// <summary>The size of chat text; 0 follows the interface's text size.</summary>
        public double ChatFontSize { get; set; }

        /// <summary>The font of the interface and the chat by name; empty is the usual one.</summary>
        public string InterfaceFont { get; set; } = string.Empty;
        public bool ShowTimestamps { get; set; } = true;

        /// <summary>Lines in a chat where another day begins and where the messages you have not seen begin.</summary>
        public bool ShowChatDividers { get; set; } = true;
        public bool Use24HourClock { get; set; }

        /// <summary>"8pm SLT" in chat and notices is a link that tells the user's own time.</summary>
        public bool LinkGridTimes { get; set; } = true;
        public bool ShowSeconds { get; set; }
        public bool AutoScrollTranscript { get; set; } = true;

        /// <summary>A card about a resident when the pointer rests on their name in the chat and in lists.</summary>
        public bool ShowPersonCards { get; set; } = true;

        /// <summary>One line with a count for what an object says again and again.</summary>
        public bool JoinRepeatedChat { get; set; } = true;

        /// <summary>Official ShowScriptErrors: show your own objects' debug-channel messages at all (default on).</summary>
        public bool ShowScriptErrors { get; set; } = true;

        /// <summary>
        /// Official ShowScriptErrorsLocation 1 (the default): your script errors go to the Script Debug window with an icon over
        /// the object; false (location 0) shows them in nearby chat.
        /// </summary>
        public bool ScriptErrorsInWindow { get; set; } = true;
        public double WindowWidth { get; set; } = 1180;
        public double WindowHeight { get; set; } = 760;

        /// <summary>Where each kind of window was last, by class name.</summary>
        public Dictionary<string, WindowPlacement> WindowPlacements { get; set; } = [];

        /// <summary>The order of Nearby people: 0 nearest first, 1 by name, 2 newest first, 3 who spoke last.</summary>
        public int NearbySort { get; set; }

        /// <summary>
        /// RestrainedLove (RLV): scripts in objects you own may restrict and control the viewer with @commands.
        /// Off by default, as the official viewer has no such feature.
        /// </summary>
        public bool RlvEnabled { get; set; }

        /// <summary>Show the @command lines your objects send in nearby chat instead of hiding them (RLV debugging).</summary>
        public bool RlvShowCommands { get; set; }

        /// <summary>
        /// Answer <c>@version</c>, <c>@getblacklist</c>, <c>@list</c>, <c>@except</c> and <c>@stopim</c> that residents
        /// send by instant message (the reference's RLVaEnableIMQuery; off by default here). <c>@list</c> and
        /// <c>@except</c> still ask first.
        /// </summary>
        public bool RlvAnswerInstantMessageQueries { get; set; }

        /// <summary>Send chat that <c>@redirchat</c> redirects as several messages when it is too long for one (RLVaSplitRedirectChat).</summary>
        public bool RlvSplitRedirectedChat { get; set; }

        /// <summary>Add the attachment point to a worn <c>#RLV</c> item's name (RLVaSharedInvAutoRename, on by default).</summary>
        public bool RlvRenameSharedItemsOnWear { get; set; } = true;

        /// <summary>Chat in double brackets, ((like this)), still goes through while chat is restricted (RestrainedLoveCanOOC).</summary>
        public bool RlvAllowOocChat { get; set; } = true;

        /// <summary>Chat the user may not send or read becomes "..." instead of being dropped (RestrainedLoveShowEllipsis).</summary>
        public bool RlvShowEllipsis { get; set; } = true;

        /// <summary>Force wear puts on #RLV objects that name no attachment point, at their default point (RLVaEnableSharedWear).</summary>
        public bool RlvSharedWear { get; set; } = true;

        /// <summary>Folders offered for #RLV go to the normal inventory (RestrainedLoveForbidGiveToRLV).</summary>
        public bool RlvForbidGiveToRlv { get; set; }

        /// <summary>@getoutfit leaves out clothing layers that are locked (RLVaHideLockedLayers).</summary>
        public bool RlvHideLockedLayers { get; set; }

        /// <summary>@getattach leaves out attach points that are locked (RLVaHideLockedAttachments).</summary>
        public bool RlvHideLockedAttachments { get; set; }

        /// <summary>Others see the user typing while chat is redirected (RLVaShowRedirectChatTyping).</summary>
        public bool RlvShowRedirectedChatTyping { get; set; }

        /// <summary>Clicks pass through objects @touchthis blocks (RLVaTouchThisIgnoreClicks).</summary>
        public bool RlvTouchThisIgnoresClicks { get; set; }

        /// <summary>No object may hold @setenv (RestrainedLoveNoSetEnv).</summary>
        public bool RlvNoSetEnv { get; set; }

        /// <summary>Temporary attachments may send RLV commands (RLVaEnableTemporaryAttachments).</summary>
        public bool RlvTemporaryAttachments { get; set; } = true;

        /// <summary>
        /// Per account (lower-case name): whether the next login with RLV on must start at the last location, because
        /// <c>@tploc</c> was held or the avatar was held in its seat (the reference's RLVaLoginLastLocation). An
        /// account with no entry starts at the last location, as the reference's default is.
        /// </summary>
        public Dictionary<string, bool> RlvLoginLastLocation { get; set; } = [];

        // Accessibility announcements
        public bool AnnounceChat { get; set; } = true;
        public bool AnnounceInstantMessages { get; set; } = true;
        public bool AnnounceSystemMessages { get; set; } = true;
        public bool AnnounceNotifications { get; set; } = true;

        /// <summary>NotifyMoneySpend (default on): a PaymentSent / PaymentFailure notification for L$ you pay.</summary>
        public bool NotifyMoneySpend { get; set; } = true;

        /// <summary>NotifyMoneyReceived (default on): a PaymentReceived notification for L$ paid to you.</summary>
        public bool NotifyMoneyReceived { get; set; } = true;
        public bool AnnounceOnlyWhenUnfocused { get; set; }
        public bool AnnounceRegionPresence { get; set; }

        /// <summary>The name of a parcel as a line in nearby chat, and read aloud, when the user enters it.</summary>
        public bool AnnounceParcels { get; set; }

        /// <summary>Whose lines nearby chat shows: 0 everyone's, 1 people's, 2 objects'.</summary>
        public int NearbyChatShows { get; set; }
        public bool AnnounceTypingIndicators { get; set; }
        public bool SelfVoicing { get; set; }
        public string SelfVoicingVoice { get; set; } = string.Empty;
        public int SelfVoicingRate { get; set; }
        public int SelfVoicingVolume { get; set; } = 100;
        public bool SpeakSentMessages { get; set; }

        // World
        /// <summary>
        /// Neighbouring simulators kept connected for live resident, object and terrain updates across a
        /// border. Defaults to all eight surrounding regions like the official viewer; zero disables child
        /// agents, which leaves neighbouring regions empty in the 3D view and Nearby.
        /// </summary>
        public int NeighborRegionLimit { get; set; } = 8;

        /// <summary>
        /// The official PresetGraphicActive: the graphics preset last saved or loaded (GP1); empty when none. The menu
        /// only checks it while the graphics settings still match the preset.
        /// </summary>
        public string GraphicsPresetActive { get; set; } = string.Empty;
        public int WorldQualityLevel { get; set; } = 1;

        /// <summary>Pick the quality preset from the GL_RENDERER string when the 3D context initializes.</summary>
        public bool WorldQualityAuto { get; set; }

        /// <summary>The viewer's RenderVolumeLODFactor: biases prim tessellation without changing draw distance.</summary>
        public double WorldVolumeLodBias { get; set; } = 1.0;

        /// <summary>World draw distance in metres; 0 uses the quality preset. Capping this is the main guard against very dense regions.</summary>
        public int WorldDrawDistance { get; set; } = 96;

        /// <summary>Frame-rate cap for the 3D view in frames per second; 0 renders uncapped.</summary>
        public int WorldMaximumFrameRate { get; set; }

        /// <summary>A lower cap for the 3D view while on the battery; 0 changes nothing.</summary>
        public int BatteryFrameRate { get; set; }

        /// <summary>
        /// A lower cap while another program is in front; 0 changes nothing. The official viewer waits 40 ms after each frame then
        /// (BackgroundYieldTime, llappviewer.cpp:1655), which comes to about 20 a second; the default here is easier on a laptop.
        /// </summary>
        public int BackgroundFrameRate { get; set; } = 5;

        /// <summary>Blocks that end by themselves, of every account that has used this computer.</summary>
        public List<TimedBlock> TimedBlocks { get; set; } = [];

        /// <summary>The panels at the sides of the main window, and their widths; 0 is the usual width.</summary>
        public bool HideChatsPanel { get; set; }

        public bool HidePeoplePanel { get; set; }

        public double ChatsPanelWidth { get; set; }

        public double PeoplePanelWidth { get; set; }

        /// <summary>What differs from the usual buttons under the list of chats (<see cref="SideButtons"/>).</summary>
        public List<string> SideButtonChanges { get; set; } = [];

        /// <summary>One line on coming back to the keyboard, with what was missed.</summary>
        public bool TellsWhatCameWhileAway { get; set; } = true;

        /// <summary>The data the user allows for a month, in thousands of millions of bytes; 0 for no limit. Only a warning.</summary>
        public int MonthlyDataLimitGigabytes { get; set; }

        /// <summary>When textures are loaded less sharp to need less data.</summary>
        public SaveDataChoice SaveData { get; set; } = SaveDataChoice.WhenNeeded;

        /// <summary>The month, limit and share of the last warning (<see cref="DataLimit"/>).</summary>
        public string DataLimitWarned { get; set; } = string.Empty;

        /// <summary>The Nearby map shows how far whispers, chat and shouts carry.</summary>
        public bool LocalMapShowRanges { get; set; }

        /// <summary>The grid coordinates under the names of the regions on the world map (grid_coords_chk, floater_world_map.xml:289).</summary>
        public bool MapShowCoordinates { get; set; }

        /// <summary>Changes the colours of the world for people who see some of them badly.</summary>
        public LibFopSLop.Avalonia.Models.ColorVisionMode ColorVisionMode { get; set; }

        /// <summary>How much <see cref="ColorVisionMode"/> changes, in percent.</summary>
        public int ColorVisionStrength { get; set; } = 100;

        /// <summary>The places of the teleport history on the world map.</summary>
        public bool MapShowVisited { get; set; }

        /// <summary>The user's notes about places on the world map.</summary>
        public bool MapShowNotes { get; set; } = true;

        /// <summary>
        /// HUD-only World view for text-client use: the World tab draws only the worn HUD attachments, and world
        /// meshes, textures and avatar animation are not loaded. Set it before opening the tab on a weak machine.
        /// </summary>
        public bool WorldHudOnly { get; set; }

        /// <summary>The phone opens with the 3D world instead of text only.</summary>
        public bool StartsInWorld { get; set; }

        /// <summary>On the phone people nearby are heard as soon as the 3D world is open.</summary>
        public bool JoinsVoiceInWorld { get; set; } = true;

        /// <summary>The phone app's pages: 0 as the phone is set, 1 light, 2 dark.</summary>
        public int PhoneLook { get; set; }

        /// <summary>
        /// Lite mode for weak machines and small screens: a deliberately non-official render path (clustered avatar
        /// attachments, avatar triangle/draw budgets with depth impostor cards, a coarser small-object cull) plus the
        /// graphics bundle of <see cref="GraphicsPresetStore.LiteValues"/>. See docs/viewer.md, "Lite mode".
        /// </summary>
        public bool WorldLiteMode { get; set; }

        /// <summary>
        /// Ultra-lite, on top of <see cref="WorldLiteMode"/> and only with it: the world drawn a slice per frame into a
        /// picture that follows the camera, smaller avatar budgets and <see cref="GraphicsPresetStore.UltraLiteValues"/>.
        /// See docs/viewer.md, "Ultra-lite mode".
        /// </summary>
        public bool WorldUltraLite { get; set; }

        /// <summary>The graphics settings lite mode replaced, put back when it is turned off.</summary>
        public Dictionary<string, System.Text.Json.JsonElement>? WorldLiteRestore { get; set; }

        /// <summary>3D render resolution scale (0.5–1.0), upscaled to the window by the post pass.</summary>
        public double WorldRenderScale { get; set; } = 1.0;

        /// <summary>Adapt the render scale to the observed frame time instead of using <see cref="WorldRenderScale"/>.</summary>
        public bool WorldDynamicRenderResolution { get; set; }

        /// <summary>
        /// Renders the 3D scene to a half-float target and applies the official HDR post pipeline
        /// (RenderHDREnabled, default on): probe-ambiance skies get exposure + ACES Hill at
        /// RenderTonemapMix 0.7, classic skies the legacy gamma curve. GPUs that cannot render to
        /// RGBA16F fall back to the LDR target automatically.
        /// </summary>
        public bool WorldTonemap { get; set; } = true;

        /// <summary>
        /// Revision of the render defaults this file was last saved with. Files from before
        /// <see cref="CurrentRenderDefaultsRevision"/> are migrated once on load (HDR on).
        /// </summary>
        public int? RenderDefaultsRevision { get; set; }

        /// <summary>1: WorldTonemap (RenderHDREnabled) defaults to on. 2: LogChat defaults to on (CL1).</summary>
        public const int CurrentRenderDefaultsRevision = 2;

        /// <summary>
        /// Anti-aliasing mode: 0 = none, 1 = FXAA (this client's historical post pass), 2 = SMAA
        /// (official RenderFSAAType 2). FXAA stays the default so existing captures keep their look;
        /// an unsupported context falls back to FXAA automatically.
        /// </summary>
        public int WorldAntiAliasing { get; set; } = 1;

        /// <summary>
        /// Official RenderDepthOfField (default off): the post-chain circle-of-confusion, bokeh blur
        /// and combine passes focused on the camera's focus point.
        /// </summary>
        public bool WorldDepthOfField { get; set; }

        /// <summary>
        /// Official RenderScreenSpaceReflections (default off): glossy surfaces march the previous frame's
        /// HDR colour and depth for reflections of nearby dynamic content. Needs the HDR tone-map target.
        /// </summary>
        public bool WorldScreenSpaceReflections { get; set; }

        /// <summary>
        /// AMD FidelityFX contrast-adaptive sharpening strength (official RenderCASSharpness) applied
        /// at the end of the HDR post chain, in [0, 1]; 0 disables. The official default is 0.4; this
        /// client ships off by default so stored render regression baselines keep their look.
        /// </summary>
        public double WorldCasSharpness { get; set; }

        /// <summary>Draws floating display-name/username tags above other residents in the 3D view.</summary>
        public bool WorldShowNameTags { get; set; } = true;

        /// <summary>
        /// Official RenderHideGroupTitle (default off): "Don't show my group title in my name label". Sent to the
        /// simulator as AgentUpdate AU_FLAGS_HIDETITLE, so other viewers drop the title from this avatar's tag.
        /// </summary>
        public bool HideGroupTitle { get; set; }

        /// <summary>
        /// Official RenderTrackerBeacon (default on): the world map's tracked location, landmark or friend shows a red/blue
        /// beacon with its name and distance, and an arrow points to it from the screen edge (LLTracker).
        /// </summary>
        public bool RenderTrackerBeacon { get; set; } = true;

        /// <summary>
        /// Official ShowMyComplexityChanges (default 20): seconds the AgentComplexity notices stay up; 0 turns the own
        /// complexity notices off (llavatarrendernotifier.cpp:116,238).
        /// </summary>
        public uint ShowMyComplexityChanges { get; set; } = 20;

        /// <summary>
        /// Official MediaOnAPrimUI (default on): a click on a media face focuses the media instead of running click
        /// actions or touching the object (LLToolPie::handleMediaClick).
        /// </summary>
        public bool MediaOnAPrimUI { get; set; } = true;

        /// <summary>Official ComplexityChangesPopUpDelay (default 300): seconds between over-limit visibility notices.</summary>
        public uint ComplexityChangesPopUpDelay { get; set; } = 300;

        /// <summary>Official RenderHUDObjectsWarning (default 1000): prims in one HUD before a HUD complexity warning.</summary>
        public uint RenderHUDObjectsWarning { get; set; } = 1000;

        /// <summary>Official RenderHUDTexturesWarning (default 200): unique textures in one HUD before a warning.</summary>
        public uint RenderHUDTexturesWarning { get; set; } = 200;

        /// <summary>Official RenderHUDOversizedTexturesWarning (default 6): textures of 1024x1024 or more before a warning.</summary>
        public uint RenderHUDOversizedTexturesWarning { get; set; } = 6;

        /// <summary>Official RenderHUDTexturesMemoryWarning (default 32000000): HUD texture bytes before a warning.</summary>
        public uint RenderHUDTexturesMemoryWarning { get; set; } = 32_000_000;

        /// <summary>
        /// AvatarNameTagMode "Show briefly" (with <see cref="WorldShowNameTags"/> on): tags fade out 10 s after their
        /// avatar comes into view.
        /// </summary>
        public bool WorldBriefNameTags { get; set; }

        /// <summary>The new chat lines that show for a moment over the world view.</summary>
        public WorldChatLineChoice WorldChatLines { get; set; } = WorldChatLineChoice.NearbyAndMessages;

        /// <summary>The metres to everyone else in their name tags. This client's addition.</summary>
        public bool WorldNameTagDistance { get; set; }

        /// <summary>Official UseChatBubbles (default off): nearby chat and the typing "..." under name tags.</summary>
        public bool WorldUseChatBubbles { get; set; }

        /// <summary>Objects on the Nearby map, as the official minimap always shows them.</summary>
        public bool LocalMapShowObjects { get; set; } = true;

        /// <summary>Marks what moves by physics (also small things) and what has scripts. This client's addition.</summary>
        public bool LocalMapMarkPhysical { get; set; }
        public bool LocalMapMarkScripted { get; set; }

        /// <summary>The official MiniMapShowPropertyLines.</summary>
        public bool LocalMapShowParcels { get; set; } = true;

        /// <summary>The official MiniMapRotate, but off by default: north stays at the top.</summary>
        public bool LocalMapCameraAtTop { get; set; }

        /// <summary>
        /// The official ShowPropertyLines preference (default off): draws ownership-coloured parcel
        /// boundary ribbons that follow the terrain (LLViewerParcelOverlay::renderPropertyLines).
        /// </summary>
        public bool WorldShowPropertyLines { get; set; }

        /// <summary>
        /// The official ShowBanLines preference (default 1, on collision): 0 hides ban walls, 2 draws them whenever
        /// the simulator reports a nearby blocked parcel (World > Show > Ban Lines).
        /// </summary>
        public int WorldBanLinesMode { get; set; } = 1;

        /// <summary>
        /// The official ShowParcelOwners view toggle (default off): tints the terrain with the parcel
        /// ownership overlay, green for the agent's land, cyan group, red other, orange for sale and
        /// purple auction (LLDrawPoolTerrain::hilightParcelOwners).
        /// </summary>
        public bool WorldShowParcelOwners { get; set; }

        /// <summary>
        /// The official RenderHiddenSelections preference (default off): draws a dim additive pass of
        /// the selection silhouette where it is behind other geometry, so occluded selections remain
        /// visible (LLSelectMgr::renderOneSilhouette's hidden-selection branch).
        /// </summary>
        public bool WorldShowHiddenSelection { get; set; }

        /// <summary>BulkUpload2KTextures (official default on): bulk uploads keep textures up to 2048 px instead of 1024.</summary>
        public bool BulkUpload2KTextures { get; set; } = true;

        /// <summary>Build > Options > Select Only My Objects (SelectOwnedOnly, official default off).</summary>
        public bool SelectOwnedOnly { get; set; }

        /// <summary>Build > Options > Select Only Movable Objects (SelectMovableOnly, official default off).</summary>
        public bool SelectMovableOnly { get; set; }

        /// <summary>Only objects the agent may copy. This client's addition.</summary>
        public bool SelectCopyableOnly { get; set; }

        /// <summary>Only objects the agent cannot move. This client's addition.</summary>
        public bool SelectLockedOnly { get; set; }

        /// <summary>Build > Options > Select Invisible Objects (SelectInvisibleObjects, official default on).</summary>
        public bool SelectInvisibleObjects { get; set; } = true;

        /// <summary>
        /// Build > Options > Select By Surrounding (RectangleSelectInclusive, official default on): the rectangle takes
        /// only objects it surrounds. The settings.xml comment says the opposite; the code passes it as all_verts.
        /// </summary>
        public bool RectangleSelectInclusive { get; set; } = true;

        /// <summary>TargetFPS for auto-tune (official default 15).</summary>
        public int WorldTargetFps { get; set; } = 15;

        /// <summary>TuningFPSStrategy: 0 avatars only, 1 scene and avatars (default), 2 scene only.</summary>
        public int WorldTuningStrategy { get; set; } = 1;

        /// <summary>AutoTuneLock: keep tuning after the target is reached; a locked tuner starts with the viewer (KeepAutoTuneLock).</summary>
        public bool WorldAutoTuneLock { get; set; }

        /// <summary>AutoTuneImpostorByDistEnabled (default off).</summary>
        public bool WorldAutoTuneImpostorByDistance { get; set; }

        /// <summary>AutoTuneImpostorFarAwayDistance (64 m).</summary>
        public int WorldAutoTuneImpostorDistance { get; set; } = 64;

        /// <summary>
        /// Bulk content permissions (floater_bulk_perms.xml / BulkChange* settings): asset types to change, as a
        /// bit per <see cref="BulkPermissionTypes"/> entry (official default: every type).
        /// </summary>
        public int BulkChangeTypes { get; set; } = -1;

        /// <summary>BulkChangeShareWithGroup (default off).</summary>
        public bool BulkChangeShareWithGroup { get; set; }

        /// <summary>BulkChangeEveryoneCopy (default off).</summary>
        public bool BulkChangeEveryoneCopy { get; set; }

        /// <summary>BulkChangeNextOwnerModify (default off).</summary>
        public bool BulkChangeNextOwnerModify { get; set; }

        /// <summary>BulkChangeNextOwnerCopy (default off).</summary>
        public bool BulkChangeNextOwnerCopy { get; set; }

        /// <summary>BulkChangeNextOwnerTransfer (default on).</summary>
        public bool BulkChangeNextOwnerTransfer { get; set; } = true;

        /// <summary>The official RenderAttachedLights preference (default on): lights on attachments light the scene.</summary>
        public bool WorldRenderAttachedLights { get; set; } = true;

        /// <summary>The official RenderAttachedParticles preference (default on): particle sources on attachments emit.</summary>
        public bool WorldRenderAttachedParticles { get; set; } = true;

        /// <summary>The most particles at one time (RenderMaxPartCount), 0 for none.</summary>
        public int WorldParticleLimit { get; set; } = WorldParticleSimulator.UsualLimit;

        /// <summary>Do not draw the trees and grass of the land tools. Plants made of prims or mesh stay.</summary>
        public bool WorldHidePlants { get; set; }

        /// <summary>Holds the scenery still: no particles, moving textures, waves, drifting clouds, spinning objects or wind.</summary>
        public bool WorldLessMotion { get; set; }

        /// <summary>The official "sunbeacon" setting: a 50 m marker toward the sun (default off).</summary>
        public bool WorldSunBeacon { get; set; }

        /// <summary>The official "moonbeacon" setting: a 50 m marker toward the moon (default off).</summary>
        public bool WorldMoonBeacon { get; set; }

        /// <summary>The official RenderLightRadius setting (default off): show selected lights' radius.</summary>
        public bool WorldShowLightRadius { get; set; }

        /// <summary>The official ShowSelectionBeam preference (default on): grab beam dots.</summary>
        public bool WorldShowSelectionBeam { get; set; } = true;

        /// <summary>The lines over the 3D view for composing a picture (<see cref="Controls.PictureGuide"/>).</summary>
        public int PictureGuide { get; set; }

        /// <summary>LSLFindCaseInsensitivity (default off): the script editor's Search / Replace ignores case.</summary>
        public bool LslFindCaseInsensitive { get; set; }

        /// <summary>_NACL_LSLPreprocessor: #include, #define, switch and the rest work in LSL scripts. A script that uses none of them is stored as it is.</summary>
        public bool ScriptPreprocessor { get; set; } = true;

        /// <summary>_NACL_PreProcLSLSwitch: switch, case and break.</summary>
        public bool ScriptSwitches { get; set; } = true;

        /// <summary>_NACL_PreProcLSLLazyLists: (integer)list[index] and list[index] = value.</summary>
        public bool ScriptLazyLists { get; set; } = true;

        /// <summary>_NACL_PreProcLSLOptimizer: leave out functions and global variables nothing uses.</summary>
        public bool ScriptRemoveUnused { get; set; } = true;

        /// <summary>_NACL_PreProcLSLTextCompress: as little space as possible in what the compiler gets.</summary>
        public bool ScriptCompact { get; set; }

        /// <summary>_NACL_PreProcHDDIncludeLocation: the folder #include takes files from after the inventory. Empty is none.</summary>
        public string ScriptIncludeFolder { get; set; } = string.Empty;

        /// <summary>The script editor's zoomed font size (0 = the theme's default); every editor window opens at it.</summary>
        public double ScriptEditorFontSize { get; set; }

        /// <summary>InventoryFavoritesUseStar (default on): star on favourite items and folders.</summary>
        public bool InventoryFavoritesUseStar { get; set; } = true;

        /// <summary>InventoryFavoritesUseHollowStar (default on): hollow star on closed folders holding a favourite.</summary>
        public bool InventoryFavoritesUseHollowStar { get; set; } = true;

        /// <summary>InventoryFavoritesColorText (default on): favourites in the favourite colour.</summary>
        public bool InventoryFavoritesColorText { get; set; } = true;

        /// <summary>InventoryAddAttachmentBehavior (default 0): 0 adds an attachment, 1 replaces the point's.</summary>
        public int InventoryAddAttachmentBehavior { get; set; }

        /// <summary>
        /// MultiModeDoubleClickFolder (default 0): double-click on a folder in the multi-folder tree. 0 expands and
        /// collapses it, 1 opens a new single-folder window, 2 switches this window to single-folder view.
        /// </summary>
        public int InventoryMultiModeDoubleClickFolder { get; set; }

        /// <summary>SingleModeDoubleClickOpenWindow (default off): double-click on a folder in single-folder view opens a new window.</summary>
        public bool InventorySingleModeDoubleClickOpenWindow { get; set; }

        /// <summary>FindOriginalOpenWindow (default off): Find original opens a new single-folder window on the original.</summary>
        public bool InventoryFindOriginalOpenWindow { get; set; }

        /// <summary>GridResolution (default 0.5 m): the world build grid's unit.</summary>
        public float GridResolution { get; set; } = 0.5f;

        /// <summary>GridDrawSize (default 12 m): the planar snapping grid's radius.</summary>
        public float GridDrawSize { get; set; } = 12f;

        /// <summary>GridSubUnit (default off): snap to GridSubdivision sub-units.</summary>
        public bool GridSubUnit { get; set; }

        /// <summary>GridOpacity (default 0.7): alpha of the snap guides.</summary>
        public float GridOpacity { get; set; } = 0.7f;

        /// <summary>ScaleStretchTextures (default on): textures grow with the object instead of repeating more often.</summary>
        public bool StretchTextures { get; set; } = true;

        /// <summary>ScaleUniform (default off): a stretch moves both sides instead of holding the other one.</summary>
        public bool StretchBothSides { get; set; }

        /// <summary>Who spoke last comes first in the list of who is in a group chat, instead of the order by name.</summary>
        public bool ShowsSpeakersFirst { get; set; }

        /// <summary>GridMode (default 0): 0 world, 1 local, 2 reference.</summary>
        public int GridMode { get; set; }

        /// <summary>
        /// The official EnableSelectionHints preference (default true, llhudeffectpointat.cpp): selecting
        /// an object broadcasts LL_HUD_EFFECT_POINTAT so nearby viewers see the avatar point at it.
        /// </summary>
        public bool WorldSelectionHints { get; set; } = true;

        /// <summary>
        /// The official EnableLookAtTarget preference (default true, llhudeffectlookat.cpp): mouselook
        /// broadcasts LL_HUD_EFFECT_LOOKAT so nearby viewers see where the avatar is looking.
        /// </summary>
        public bool WorldLookAtHints { get; set; } = true;

        /// <summary>
        /// The official LimitLookAtTarget preference (default true, llhudeffectlookat.cpp:428-450): object look-at
        /// targets are sent as a point at most 2 m from the head, so others cannot tell exactly what we look at.
        /// </summary>
        public bool WorldLimitLookAtTarget { get; set; } = true;

        /// <summary>DoNotDisturbModeResponse: the auto-reply sent while Do Not Disturb is on (empty uses the official default).</summary>
        public string DoNotDisturbResponse { get; set; } = string.Empty;

        /// <summary>
        /// The official SwitchToSharedEnvAfterTeleport preference (default true, llagent.cpp:4215-4219): a teleport drops
        /// the personal (local) environment and returns to the shared one.
        /// </summary>
        public bool SwitchToSharedEnvironmentAfterTeleport { get; set; } = true;

        /// <summary>
        /// The official RenderUnloadedAvatar preference (default false, settings.xml): with it off an
        /// incomplete avatar draws the loading particle cloud instead of a default body
        /// (LLVOAvatar::idleUpdateLoadingEffect).
        /// </summary>
        public bool WorldRenderUnloadedAvatars { get; set; }

        /// <summary>
        /// What a double click on land or an object does, matching the official key bindings
        /// walk_to/teleport_to (key_bindings.xml, bound from the Move preferences tab): 0 = no action
        /// (the official default, where the second click behaves like a normal click), 1 = walk to the
        /// clicked point with the client autopilot, 2 = teleport within the region to the clicked point.
        /// </summary>
        public int WorldDoubleClickAction { get; set; }

        /// <summary>
        /// Renders remote avatars beyond a distance threshold as cached billboard impostors instead of
        /// fully skinned geometry, matching the official viewer's avatar impostor tier.
        /// </summary>
        public bool WorldAvatarImpostors { get; set; } = true;

        /// <summary>
        /// ARC-style complexity limit for remote avatars. Avatars above it render as flat-coloured jelly
        /// dolls with their attachments hidden, as the official RenderAvatarMaxComplexity does; 0 means
        /// unlimited (never jelly). The official settings.xml default is also 0, but its feature table
        /// replaces it with 35,000 to 350,000 by GPU class (featuretable.txt), which this viewer does not do.
        /// </summary>
        public uint WorldAvatarMaxComplexity { get; set; }

        /// <summary>
        /// Official RenderAutoMuteSurfaceAreaLimit: with a non-zero complexity limit, a remote avatar
        /// whose worn linksets exceed this estimated surface area (sum of each prim's largest axis) is
        /// drawn as a jelly doll. 0 disables the rule; it is ignored entirely while the complexity
        /// limit itself is 0, matching LLVOAvatar::isTooComplex (llvoavatar.cpp:8823-8845).
        /// </summary>
        public double WorldAvatarMaxAttachmentArea { get; set; } = 1000.0;

        /// <summary>
        /// Official RenderAvatarComplexityMode: whether the complexity/area limits apply to everyone
        /// (default), spare friends, or apply only to friends (everyone else is a jelly doll).
        /// </summary>
        public WorldAvatarComplexityMode WorldAvatarComplexityMode { get; set; }

        /// <summary>
        /// Per-avatar render overrides, matching the official LLRenderMuteList visual-mute setting:
        /// NeverRender always jelly-dolls the resident, AlwaysRender exempts them from the complexity
        /// limit, and blocking still hides the avatar either way.
        /// </summary>
        public Dictionary<Guid, WorldAvatarRenderMode> WorldAvatarRenderModes { get; set; } = [];

        /// <summary>
        /// Draw jelly dolls with the UUID-derived calcMutedAVColor spectrum instead of the official
        /// grey. The released viewer compiles without COLORIZE_JELLYDOLLS, so grey is the default.
        /// </summary>
        public bool WorldAvatarColorizeJellyDolls { get; set; }

        /// <summary>
        /// Environment time override: 0 follows the estate/region clock, 1 sunrise, 2 day, 3 sunset,
        /// 4 night. The presets fix the day-cycle position so the scene is visible regardless of the
        /// region's current time.
        /// </summary>
        public int WorldEnvironmentTime { get; set; }

        // Network
        /// <summary>
        /// Total simulator bandwidth requested with AgentThrottle, in Kbps. The default channel shares are
        /// scaled proportionally, so texture and asset traffic keeps most of the allocation.
        /// </summary>
        public int NetworkBandwidthKbps { get; set; } = 3000;

        /// <summary>The official viewer's own port (ConnectionPort).</summary>
        public const int UsualConnectionPort = 13000;

        /// <summary>Use one fixed local port for the simulators, from the next sign-in (ConnectionPortEnabled).</summary>
        public bool ConnectionPortEnabled { get; set; }

        public int ConnectionPort { get; set; } = UsualConnectionPort;

        /// <summary>The usual port of a SOCKS proxy (Socks5ProxyPort).</summary>
        public const int UsualSocksPort = 1080;

        /// <summary>Send the simulator traffic through a SOCKS 5 proxy from the next sign-in (Socks5ProxyEnabled).</summary>
        public bool SocksProxyEnabled { get; set; }

        public string SocksProxyHost { get; set; } = string.Empty;

        public int SocksProxyPort { get; set; } = UsualSocksPort;

        /// <summary>Empty for a proxy without authentication (Socks5AuthType).</summary>
        public string SocksProxyUserName { get; set; } = string.Empty;

        public string? ProtectedSocksProxyPassword { get; set; }

        /// <summary>
        /// Web requests take the proxy as well. HttpProxyType is None by default, which leaves the sign-in outside; here the
        /// one switch covers both unless this is off.
        /// </summary>
        public bool SocksProxyForWeb { get; set; } = true;

        /// <summary>The service that translates chat, with the user's own account (TranslationService).</summary>
        public ChatTranslationService ChatTranslationService { get; set; }

        public string? ProtectedChatTranslationKey { get; set; }

        /// <summary>The language chat is translated into, or empty for the one of this computer (TranslateLanguage).</summary>
        public string ChatTranslationLanguage { get; set; } = string.Empty;

        /// <summary>The address of an Azure resource, or empty for the usual one.</summary>
        public string ChatTranslationAddress { get; set; } = string.Empty;

        /// <summary>The region of an Azure resource, or empty for a global one.</summary>
        public string ChatTranslationRegion { get; set; } = string.Empty;

        /// <summary>Translate what people say nearby, in groups and in conferences without asking (TranslateChat).</summary>
        public bool TranslateChat { get; set; }

        /// <summary>With <see cref="TranslateChat"/>, instant messages too.</summary>
        public bool TranslateInstantMessages { get; set; }

        /// <summary>With <see cref="TranslateChat"/>, what objects say too.</summary>
        public bool TranslateObjectChat { get; set; }

        /// <summary>Camera view preset: 0 Rear (default), 1 Front, 2 Side (official CameraPreset).</summary>
        public int CameraPreset { get; set; }

        /// <summary>Camera views the resident saved, and the name of the one in use; empty for the presets above.</summary>
        public List<SavedCameraView> CameraViews { get; set; } = [];
        public string CameraView { get; set; } = string.Empty;

        /// <summary>The most lines a film's picture has (0: as many as the view), its pictures a second, and what is in it.</summary>
        public int FilmHeight { get; set; } = 1080;
        public int FilmRate { get; set; } = 30;
        public bool FilmSound { get; set; } = true;
        public bool FilmInterface { get; set; }

        /// <summary>Seconds from one picture to the next in a time-lapse film; 0 films at real speed.</summary>
        public int FilmLapse { get; set; }

        /// <summary>Where films go; empty for the user's videos.</summary>
        public string FilmFolder { get; set; } = string.Empty;

        /// <summary>The last choices of the snapshot window, which Snapshot to disk uses too; the folder is empty for the user's pictures.</summary>
        public int SnapshotSize { get; set; }
        public int SnapshotWidth { get; set; } = 1920;
        public int SnapshotHeight { get; set; } = 1080;
        public int SnapshotFormat { get; set; }
        public int SnapshotQuality { get; set; } = 75;
        public bool SnapshotInterface { get; set; }
        public bool SnapshotHud { get; set; }
        public bool SnapshotHideAvatars { get; set; }
        public string SnapshotFolder { get; set; } = string.Empty;

        /// <summary>Camera paths the resident kept (<see cref="World.CameraPath"/>).</summary>
        public List<SavedCameraPath> CameraPaths { get; set; } = [];

        // Chat
        public bool SendTypingIndicators { get; set; } = true;

        /// <summary>Closes the (( of a line that forgot to.</summary>
        public bool CloseBrackets { get; set; }
        /// <summary>
        /// Keep nearby/IM transcripts and the conversation log on disk. On by default, as the official per-account
        /// defaults are (<c>KeepConversationLogTranscripts</c> 2, <c>LogNearbyChat</c> 1).
        /// </summary>
        public bool LogChat { get; set; } = true;

        /// <summary>Chats an account does not save although <see cref="LogChat"/> is on.</summary>
        public List<UnsavedChat> UnsavedChats { get; set; } = [];

        /// <summary>Saved chats older than this many days are deleted at sign-in; 0 keeps them.</summary>
        public int KeepChatsDays { get; set; }

        // Audio (official settings.xml defaults; audio_update_volume, llvieweraudio.cpp:403-470)
        public double AudioLevelMaster { get; set; } = 1.0;
        public double AudioLevelSfx { get; set; } = 0.5;
        public double AudioLevelUi { get; set; } = 0.5;
        public double AudioLevelAmbient { get; set; } = 0.5;
        public double AudioLevelMusic { get; set; } = 0.3;
        public double AudioLevelMedia { get; set; } = 0.3;
        public double AudioLevelRolloff { get; set; } = 1.0;
        public double AudioLevelUnderwaterRolloff { get; set; } = 5.0;
        public double AudioLevelDoppler { get; set; } = 1.0;
        public double AudioLevelWind { get; set; } = 0.5;
        public bool MuteAudio { get; set; }
        public bool MuteSounds { get; set; }
        public bool MuteUi { get; set; }
        public bool MuteAmbient { get; set; }
        public bool MuteMusic { get; set; }

        /// <summary>The device for sounds and music (its endpoint id), or "Default". Voice has its own.</summary>
        public string SoundOutputAudioDevice { get; set; } = "Default";

        /// <summary>The keyboard's music keys steer the viewer's music while it plays.</summary>
        public bool UseMediaKeys { get; set; } = true;

        public bool MuteMedia { get; set; }
        public bool MuteWhenMinimized { get; set; }
        public bool EnableGestureSounds { get; set; } = true;
        public bool EnableCollisionSounds { get; set; } = true;

        /// <summary>PlaySoundNewConversation (default on): a new incoming conversation plays UISndNewIncomingIMSession.</summary>
        public bool PlaySoundNewConversation { get; set; } = true;

        /// <summary>The PlaySound* settings: what else makes a sound when it arrives (all off by default).</summary>
        public MessageSounds MessageSounds { get; set; }

        /// <summary>NameTagShowFriends (default off): the names of friends stand out in name tags.</summary>
        public bool NameTagFriends { get; set; }

        /// <summary>GroupTitlesTagMode: 0 no group titles in name tags, 1 only the user's own, 2 all (the default).</summary>
        public int NameTagTitles { get; set; } = 2;

        /// <summary>NameTagShowUsernames (default on).</summary>
        public bool NameTagUsernames { get; set; } = true;

        /// <summary>RenderNameShowSelf (default on): the user's own name tag.</summary>
        public bool NameTagSelf { get; set; } = true;

        /// <summary>MouseSensitivity in mouselook, as a multiple of the usual speed.</summary>
        public double MouselookSensitivity { get; set; } = 1;

        /// <summary>InvertMouse (default off): in mouselook, moving the mouse up looks down.</summary>
        public bool MouselookInvert { get; set; }

        /// <summary>FirstPersonAvatarVisible (default off): the own body below the neck is drawn in mouselook.</summary>
        public bool MouselookShowBody { get; set; }

        /// <summary>The camera goes to an object when its edit window opens, and back when it closes (EditCameraMovement).</summary>
        public bool EditCameraMovement { get; set; }

        /// <summary>The camera shows the part of the body that is being changed (AppearanceCameraMovement).</summary>
        public bool AppearanceCameraMovement { get; set; } = true;

        /// <summary>CameraAngle: the vertical view angle in degrees. The Zoom shortcuts change it.</summary>
        public double ViewAngle { get; set; } = 60;

        /// <summary>Factor for worn HUDs, each at its own place on the screen (HUDScaleFactor).</summary>
        public double WorldHudSize { get; set; } = 1;

        /// <summary>CameraOffsetScale: how far the camera follows behind, as a multiple of the usual distance.</summary>
        public double CameraDistanceScale { get; set; } = 1;

        /// <summary>LetterKeysFocusChatBar (default off): a letter typed in the world starts a chat line instead of moving.</summary>
        public bool LetterKeysStartChat { get; set; }

        /// <summary>ArrowKeysAlwaysMove (default off): the arrow keys move the avatar while the world's chat box has the focus.</summary>
        public bool ArrowKeysAlwaysMove { get; set; }

        /// <summary>PlayTypingAnim (default on): the avatar types in the air while the user writes nearby chat.</summary>
        public bool PlayTypingAnimation { get; set; } = true;

        /// <summary>PlayChatAnim (default on): the avatar moves its hands when nearby chat is said, whispered or shouted.</summary>
        public bool PlayTalkAnimation { get; set; } = true;

        /// <summary>AutomaticFly (default on): holding Jump takes off.</summary>
        public bool JumpTakesOff { get; set; } = true;

        /// <summary>AFKTimeout: seconds without any input until the avatar goes away; 0 is never.</summary>
        public int AwaySeconds { get; set; } = 300;

        /// <summary>Minutes of being away after which the viewer signs out; 0 is never.</summary>
        public int SignOutAfterAwayMinutes { get; set; }

        /// <summary>Keep the computer from going to sleep by itself during a session.</summary>
        public bool KeepComputerAwake { get; set; }

        /// <summary>Which windows are left out of screenshots and shared screens.</summary>
        public ScreenPrivacyMode ScreenPrivacy { get; set; }

        /// <summary>Another theme between two times of this computer's day, in minutes after midnight.</summary>
        public bool ThemeByClock { get; set; }
        public ViewerTheme NightTheme { get; set; } = ViewerTheme.Dark;
        public int NightFromMinutes { get; set; } = 20 * 60;
        public int NightToMinutes { get; set; } = 7 * 60;

        /// <summary>The theme for a time of the day.</summary>
        public ViewerTheme ThemeAt(TimeOnly now)
        {
            var isNight = ThemeByClock && Services.QuietHours.IsWithin(now, TimeOnly.MinValue.AddMinutes(NightFromMinutes), TimeOnly.MinValue.AddMinutes(NightToMinutes));
            return isNight ? NightTheme : Theme;
        }

        /// <summary>Do Not Disturb by itself between two times of this computer's day, in minutes after midnight.</summary>
        public bool QuietHours { get; set; }
        public int QuietFromMinutes { get; set; } = 22 * 60;
        public int QuietToMinutes { get; set; } = 7 * 60;

        /// <summary>Say so when the number of running scripts in the region changes by this much; 0 is never.</summary>
        public int ScriptCountJump { get; set; }

        /// <summary>Sit down on the ground while away, and stand up again afterwards.</summary>
        public bool SitWhenAway { get; set; }

        /// <summary>Teleport home a minute before the region restarts, which would sign the avatar out.</summary>
        public bool LeaveBeforeRestart { get; set; }

        /// <summary>Go back to the same place once a region left this way is up again.</summary>
        public bool ReturnAfterRestart { get; set; }

        /// <summary>Take the permission to animate the avatar back from other people's furniture when standing up.</summary>
        public bool RevokeAnimationsOnStand { get; set; }

        /// <summary>Metres at which floating text over objects starts to fade; 0 for none.</summary>
        public int FloatingTextDistance { get; set; } = 8;

        /// <summary>Ask again before a payment of more L$ than this; <see cref="PayChoices.NeverConfirm"/> for never.</summary>
        public int PayConfirmAbove { get; set; } = PayChoices.UsualConfirmation;

        /// <summary>The space that downloaded assets and decoded textures may take on disk together (<see cref="DiskSpace"/>).</summary>
        public int DiskCacheMegabytes { get; set; } = DiskSpace.DefaultMegabytes;

        /// <summary>
        /// PlaySoundChatMention (default off): a message that mentions you plays UISndChatMention instead of the
        /// new-message chime (llimview.cpp:202-286).
        /// </summary>
        public bool PlaySoundChatMention { get; set; }

        /// <summary>Texts that set off an alert when they appear anywhere in a chat line (TA1).</summary>
        public List<string> ChatAlertTexts { get; set; } = [];

        /// <summary>Play a sound when an incoming chat line holds an alert text.</summary>
        public bool ChatAlertSoundEnabled { get; set; } = true;

        /// <summary>The sound asset an alert text plays (default UISndAlert).</summary>
        public Guid ChatAlertSound { get; set; } = Audio.SoundIds.UiAlert;

        /// <summary>Highlight alert texts in the chat transcript.</summary>
        public bool ChatAlertHighlight { get; set; } = true;

        /// <summary>Chat lines holding one of these texts are left out; instant messages from people never are.</summary>
        public List<string> HiddenChatTexts { get; set; } = [];

        /// <summary>Leave out only what objects say, not residents.</summary>
        public bool HiddenChatObjectsOnly { get; set; } = true;

        /// <summary>Regions whose going down and coming back is reported.</summary>
        public List<string> WatchedRegions { get; set; } = [];

        /// <summary>Inventory folders that cannot be moved or deleted in this viewer.</summary>
        public List<Guid> ProtectedFolders { get; set; } = [];

        /// <summary>The keys the user changed, by action (<see cref="Input.KeyMap"/>); empty text is no key.</summary>
        public Dictionary<string, string> Keys { get; set; } = [];

        /// <summary>Flash the taskbar button on an instant message, mention or alert text while another program is in front.</summary>
        public bool FlashTaskbar { get; set; } = true;

        /// <summary>The number of unread messages on the taskbar button, and buttons under its preview.</summary>
        public bool ShowTaskbarState { get; set; } = true;

        /// <summary>The sleep timer signs out as well, not only stops the music.</summary>
        public bool SleepTimerSignsOut { get; set; }

        /// <summary>
        /// The saved accounts in the menu of the taskbar button. Off at first: Windows keeps that menu, with the names, and
        /// shows it while no viewer runs.
        /// </summary>
        public bool ShowAccountsInTaskbarMenu { get; set; }

        /// <summary>
        /// Instant messages, mentions and alert texts in a small window in the corner of the screen while another program is in
        /// front. Off at first: others may see the screen.
        /// </summary>
        public bool ShowMessagePopups { get; set; }

        /// <summary>A minimised viewer is an icon in the notification area instead of a taskbar button (QL11).</summary>
        public bool MinimizeToNotificationArea { get; set; }

        /// <summary>Sign in again by itself when the connection is lost (QL10).</summary>
        public bool ReconnectAutomatically { get; set; }

        /// <summary>Say when a friend signs in or out (ChatOnlineNotification).</summary>
        public bool FriendOnlineNotices { get; set; } = true;

        /// <summary>The list of friends whose coming and going is told; empty for all of them.</summary>
        public string FriendNoticeList { get; set; } = string.Empty;

        /// <summary>The list of friends whose teleport offers are accepted at once; empty for none.</summary>
        public string TeleportAcceptList { get; set; } = string.Empty;

        /// <summary>Hide chat, messages and requests of one person or their objects while they come as a flood.</summary>
        public bool FloodProtection { get; set; } = true;

        /// <summary>Whose coming and going nearby chat reports (QL5).</summary>
        public ArrivalAlertRange ArrivalAlertRange { get; set; }

        /// <summary>Nearby chat names accounts in the region that are younger than this many days; 0 for never.</summary>
        public int NewAccountDays { get; set; }

        /// <summary>Say when the region entered runs another simulator version than the last one.</summary>
        public bool SimulatorVersionNotices { get; set; }

        /// <summary>Report people leaving as well as arriving.</summary>
        public bool ArrivalAlertDepartures { get; set; } = true;

        /// <summary>Play UISndAlert when someone arrives.</summary>
        public bool ArrivalAlertSound { get; set; }

        /// <summary>Decline these without asking when they come from someone who is not a friend (QL3).</summary>
        public bool AutoDeclineTeleportOffers { get; set; }
        public bool AutoDeclineFriendshipOffers { get; set; }
        public bool AutoDeclineGroupInvitations { get; set; }
        public bool AutoDeclineInventoryOffers { get; set; }

        /// <summary>AutoAcceptNewInventory: notecards, landmarks and textures are taken without asking.</summary>
        public bool AutoAcceptInventoryOffers { get; set; }

        /// <summary>ShowNewInventory (on upstream, off here): what was accepted without asking is opened as well.</summary>
        public bool OpenAcceptedItems { get; set; }

        /// <summary>ObscureBalanceInStatusBar (default off): the L$ balance in the main window is covered.</summary>
        public bool HideBalance { get; set; }

        /// <summary>
        /// Hold back instant messages, calls, conferences and teleport requests of people who are not friends, until the user opens
        /// a chat with them (VoiceCallsFriendsOnly).
        /// </summary>
        public bool HideStrangerMessages { get; set; }

        /// <summary>Answer the first instant message of someone who is not a friend with <see cref="AutoResponseText"/>.</summary>
        public bool AutoResponseEnabled { get; set; }
        public string AutoResponseText { get; set; } = string.Empty;

        /// <summary>The user's own names and colours for residents (QL6).</summary>
        public Dictionary<Guid, PersonLabel> PersonLabels { get; set; } = [];

        /// <summary>The user's own lists of people (<see cref="Services.PeopleLists"/>).</summary>
        public Dictionary<string, List<Guid>> PeopleLists { get; set; } = [];

        /// <summary>The colours of those lists that have one, by the list's name (<see cref="PersonLabel.Colors"/>).</summary>
        public Dictionary<string, string> PeopleListColors { get; set; } = [];

        /// <summary>The last searches of the directory (<see cref="Services.RecentSearches"/>).</summary>
        public List<RecentSearch> RecentSearches { get; set; } = [];

        /// <summary>What new LSL and Lua scripts begin with (<see cref="Scripting.NewScriptText"/>); empty is the grid's own beginning.</summary>
        public string NewScriptLsl { get; set; } = string.Empty;
        public string NewScriptLua { get; set; } = string.Empty;

        /// <summary>Searches of the inventory window kept by name.</summary>
        public List<SavedInventorySearch> InventorySearches { get; set; } = [];

        /// <summary>Objects that stay hidden on this computer (QL8).</summary>
        public List<HiddenObject> HiddenObjects { get; set; } = [];

        /// <summary>The user's own internet radio stations.</summary>
        public List<Models.MusicStation> MusicStations { get; set; } = [];

        /// <summary>Sounds the user silenced on this computer.</summary>
        public List<Audio.SilencedSound> SilencedSounds { get; set; } = [];

        /// <summary>Remembered answers about addresses that residents, objects and parcels supply (UF1).</summary>
        public List<UrlRule> UrlRules { get; set; } = [];

        /// <summary>Ask before a clicked web link opens (LS4). A link with a warning always asks.</summary>
        public bool ConfirmWebLinks { get; set; } = true;

        /// <summary>MediaSoundsEarLocation: 0 camera (default), 1 avatar.</summary>
        public int MediaSoundsEarLocation { get; set; }

        // Voice (settings.xml EnableVoiceChat 1, AudioLevelVoice 0.5, MuteVoice 0, VoiceEarLocation 0)
        public bool EnableVoiceChat { get; set; } = true;
        public double AudioLevelVoice { get; set; } = 0.5;
        /// <summary>The phone app has set the level above to full once, as the keys of the phone set how loud voices are.</summary>
        public bool HasPhoneVoiceLevel { get; set; }
        public bool MuteVoice { get; set; }

        /// <summary>VoiceEarLocation: 0 camera (default), 1 avatar, 2 avatar position with camera rotation.</summary>
        public int VoiceEarLocation { get; set; }

        // Talking (settings.xml PTTCurrentlyEnabled 1, PushToTalkToggle 1, AudioLevelMic 1.0, VoiceNoiseSuppressionLevel 4,
        // VoiceAutomaticGainControl 1, VoiceInputAudioDevice "Default", StopMicCaptureWhenMuted 1).
        /// <summary>PTTCurrentlyEnabled: the mic opens only while the speak control is on (otherwise it is always open).</summary>
        public bool PttCurrentlyEnabled { get; set; } = true;

        /// <summary>PushToTalkToggle: the speak control toggles on press instead of talking while held.</summary>
        public bool PushToTalkToggle { get; set; } = true;

        /// <summary>AudioLevelMic: microphone gain after processing (1 = unity, the Preferences slider spans 0-2).</summary>
        public double AudioLevelMic { get; set; } = 1.0;

        /// <summary>VoiceNoiseSuppressionLevel: 0 off, 1 low, 2 moderate, 3 high, 4 very high.</summary>
        public int VoiceNoiseSuppressionLevel { get; set; } = 4;

        public bool VoiceAutomaticGainControl { get; set; } = true;

        /// <summary>VoiceEchoCancellation (settings.xml default 1; llvoicewebrtc.cpp:542-545).</summary>
        public bool VoiceEchoCancellation { get; set; } = true;

        /// <summary>VoiceInputAudioDevice: capture endpoint id, or "Default" for the system default.</summary>
        public string VoiceInputAudioDevice { get; set; } = "Default";

        /// <summary>StopMicCaptureWhenMuted: stop the capture device 500 ms after muting (no recording indicator, no BT headset mode).</summary>
        public bool StopMicCaptureWhenMuted { get; set; } = true;

        /// <summary>VoiceVisualizerEnabled: the voice dot above avatars in voice (green waves while they speak).</summary>
        public bool VoiceVisualizerEnabled { get; set; } = true;

        /// <summary>LipSyncEnabled: classic avatar heads move their lips (Lipsync_Ooh/Aah morphs) while speaking in voice.</summary>
        public bool LipSyncEnabled { get; set; } = true;

        /// <summary>VoiceOutputAudioDevice: the render endpoint id for voice, or "Default".</summary>
        public string VoiceOutputAudioDevice { get; set; } = "Default";

        /// <summary>
        /// Per-resident voice volume (official 0..1 scale, 0.5 = normal, only non-default values kept), like the official
        /// volume_settings.xml (LLSpeakerVolumeStorage).
        /// </summary>
        public Dictionary<Guid, double> VoiceSpeakerVolumes { get; set; } = [];

        /// <summary>
        /// The official GameControl settings (Preferences > Game control): per-mode action mappings, enable flags and speed
        /// factors, Allow Roll, device dead zones/inversion and whether GameControlData goes to scripts. Preferences replaces
        /// the object on save, which is how the gamepad poll notices a change.
        /// </summary>
        public GameControlSettings GameControl { get; set; } = new();

        /// <summary>Official <c>ApplyColorImmediately</c> (default on): the colour picker previews every change.</summary>
        public bool ApplyColorImmediately { get; set; } = true;

        /// <summary>The colour picker's 32 user palette slots (ColorPaletteEntry33-64) as 0xRRGGBB; empty means grey.</summary>
        public List<uint> ColorPaletteCustom { get; set; } = [];

        /// <summary>
        /// Default permissions for new content by <see cref="LibFopSLop.Client.PermissionDefaultsCategory"/> name
        /// (LLFloaterPermsDefault); a missing category uses the official settings.xml default.
        /// </summary>
        public Dictionary<string, LibFopSLop.Client.PermissionDefaults> DefaultPermissions { get; set; } = new(StringComparer.Ordinal);

        /// <summary>Official <c>ChatAutocompleteGestures</c> (settings.xml, default on): list matching gesture triggers while typing '/' in nearby chat.</summary>
        public bool ChatAutocompleteGestures { get; set; } = true;

        /// <summary>The mute list is sorted by kind, then name (BlockPeopleSortOrder), instead of by name.</summary>
        public bool MuteListByKind { get; set; }

        /// <summary>Official <c>AutoReplace</c> (settings.xml, default off): replace keywords while typing chat.</summary>
        public bool AutoReplace { get; set; }
        public string ChatLogDirectory { get; set; } = string.Empty;

        /// <summary>The signed-in avatar's legacy name; set after login so account paths resolve.</summary>
        [JsonIgnore]
        public string PathAccountName { get; set; } = string.Empty;

        [JsonIgnore]
        public static string SettingsDirectory
        {
            get
            {
                var directory = Path.GetDirectoryName(SettingsPath);
                return string.IsNullOrEmpty(directory) ? ViewerPaths.RootDirectory : directory;
            }
        }

        [JsonIgnore]
        public static string SettingsPath
        {
            get
            {
                // The live GUI smoke can isolate preference changes from the developer's saved settings.
                var testPath = Environment.GetEnvironmentVariable("LIBFOPSLOP_VIEWER_TEST_SETTINGS");
                if (ViewerTestHooks.Enabled == true && string.IsNullOrWhiteSpace(testPath) == false)
                {
                    return testPath;
                }

                return ViewerPaths.SettingsPath;
            }
        }

        /// <summary>The bytes used by day (<see cref="DataUse"/>).</summary>
        [JsonIgnore]
        public static string DataUsePath => SettingsPath == ViewerPaths.SettingsPath
            ? Path.Combine(Path.GetDirectoryName(SettingsPath)!, "data-use.json")
            : SettingsPath + ".data-use.json";

        [JsonIgnore]
        public string ResolvedChatLogDirectory =>
            string.IsNullOrWhiteSpace(ChatLogDirectory)
                ? ViewerPaths.LogsDirectory(PathAccountName)
                : ChatLogDirectory;

        /// <summary>
        /// Where <see cref="Load"/> put a settings file it could not read, so the next save does not replace it; null
        /// when the file was read. Shown to the user once the window is up.
        /// </summary>
        [JsonIgnore]
        internal static string? UnreadableCopyPath { get; private set; }

        /// <summary>Moves an unreadable settings file aside and returns its new path, or null when that failed.</summary>
        internal static string? MoveAside(string path, DateTime now)
        {
            var target = $"{path}.bad-{now:yyyyMMdd-HHmmss}";
            try
            {
                File.Move(path, target, overwrite: true);
                return target;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Could not move the unreadable settings aside: {exception}");
                return null;
            }
        }

        /// <summary>Reads settings from JSON text, with every value brought into its range; null when the text is "null".</summary>
        internal static ViewerSettings? Parse(string json)
        {
            var settings = JsonSerializer.Deserialize<ViewerSettings>(json, SerializerOptions);
            return settings is null ? null : Sanitize(settings);
        }

        /// <summary>
        /// The file to read the settings from. Those of a test never come from the usual or the former place: a test without a
        /// file yet would otherwise start with the accounts of the person at the computer.
        /// </summary>
        internal static string? FindFile(string path, string usualPath, string formerPath)
        {
            if (File.Exists(path))
            {
                return path;
            }

            return path == usualPath && File.Exists(formerPath) ? formerPath : null;
        }

        // What the file held when this viewer read or wrote it last; null for settings that did not come from the file.
        private JsonObject? _known;
        // The file's text as this viewer left it, and whether another viewer's values are in it
        private string? _fileText;
        private bool _hasOthers;
        private readonly Lock _saveGate = new();

        public static ViewerSettings Load()
        {
            var path = FindFile(SettingsPath, ViewerPaths.SettingsPath, ViewerPaths.LegacySettingsPath);
            return path is null ? CreateFirst() : Load(path);
        }

        internal static ViewerSettings Load(string path)
        {
            try
            {
                using var turn = FileTurn.Wait(path);
                var json = File.ReadAllText(path);
                if (Parse(json) is not { } settings)
                {
                    return CreateFirst();
                }

                settings._known = ReadObject(json);
                if (settings._known is { } known)
                {
                    // A setting the file does not name yet has its usual value, or it would look changed here
                    foreach (var (name, value) in WriteObject(new ViewerSettings()))
                    {
                        if (known.ContainsKey(name) == false)
                        {
                            known[name] = value?.DeepClone();
                        }
                    }
                }

                settings._fileText = json;
                return settings;
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                Debug.WriteLine($"Could not parse viewer settings: {exception}");
                UnreadableCopyPath = MoveAside(path, DateTime.Now) ?? UnreadableCopyPath;
                return CreateFirst();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Could not read viewer settings: {exception}");
                return CreateFirst();
            }
        }

        /// <summary>The usual settings, for a file that is missing or cannot be read now. Saving them changes only what was changed.</summary>
        private static ViewerSettings CreateFirst()
        {
            var settings = new ViewerSettings();
            settings._known = WriteObject(settings);
            return settings;
        }

        private static JsonObject WriteObject(ViewerSettings settings) => JsonSerializer.SerializeToNode(settings, SerializerOptions)!.AsObject();

        private static JsonObject? ReadObject(string json)
        {
            try
            {
                return JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public void Save() => Save(SettingsPath);

        /// <summary>Writes what was changed here; what another viewer has written meanwhile stays (<see cref="SettingsMerge"/>).</summary>
        internal void Save(string path)
        {
            lock (_saveGate)
            {
                try
                {
                    RenderDefaultsRevision = CurrentRenderDefaultsRevision;
                    var mine = JsonSerializer.Serialize(this, SerializerOptions);
                    using var turn = FileTurn.Wait(path);
                    var file = File.Exists(path) ? File.ReadAllText(path) : null;
                    var next = file is null || (file == _fileText && _hasOthers == false) ? mine : WithChangesOfOthers(mine, file);
                    if (next != file)
                    {
                        OwnFiles.Replace(path, next);
                    }

                    // What the other viewer changed is not known here, so it never looks like a change of this one
                    _known = ReadObject(mine);
                    _fileText = next;
                    _hasOthers = next != mine;
                    OwnFiles.NoteSaved(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"Could not write viewer settings: {exception}");
                    OwnFiles.NoteUnsaved(path, exception);
                }
            }
        }

        private string WithChangesOfOthers(string mine, string file)
        {
            if (_known is null || ReadObject(file) is not { } saved || ReadObject(mine) is not { } own)
            {
                return mine;
            }

            try
            {
                var merged = SettingsMerge.Merge(_known, own, saved);
                if (file != _fileText)
                {
                    DiagnosticsHub.Record("settings", "Another viewer changed the settings file; both changes are kept.", new
                    {
                        kept = merged.Where(entry => JsonNode.DeepEquals(entry.Value, own[entry.Key]) == false).Select(static entry => entry.Key).ToArray(),
                    });
                }

                return merged.ToJsonString(SerializerOptions);
            }
            catch (ArgumentException exception)
            {
                // The file names a setting twice, which only happens by hand
                Debug.WriteLine($"Could not merge the viewer settings: {exception}");
                return mine;
            }
        }

        public const double MinimumChatFontSize = 9;
        public const double MaximumChatFontSize = 40;

        public double EffectiveUiScale => UiScale > 0 ? Math.Clamp(UiScale, 0.8, 2.5) : TextSizes.OfWindows;

        /// <summary>Resolves the active palette. Follow-system themes use the named light or dark set.</summary>
        public ViewerColorPalette PaletteFor(ViewerTheme theme, bool systemDark)
        {
            return theme switch
            {
                ViewerTheme.Light => LightColors,
                ViewerTheme.Dark => DarkColors,
                ViewerTheme.HighContrast => HighContrastColors,
                ViewerTheme.Custom => CustomColors,
                _ => systemDark == true ? DarkColors : LightColors,
            };
        }

        /// <summary>The palette shown in the preferences colour editor for a named theme.</summary>
        public ViewerColorPalette EditingPalette(ViewerTheme theme)
        {
            return theme switch
            {
                ViewerTheme.Light => LightColors,
                ViewerTheme.Dark => DarkColors,
                ViewerTheme.HighContrast => HighContrastColors,
                _ => CustomColors,
            };
        }

        /// <summary>
        /// Moves a settings file saved before the current render defaults onto them once: older files
        /// stored the old WorldTonemap default (off), which would otherwise pin the LDR look forever.
        /// </summary>
        internal static void MigrateRenderDefaults(ViewerSettings settings)
        {
            var revision = settings.RenderDefaultsRevision ?? 0;
            if (revision < 1)
            {
                settings.WorldTonemap = true;
            }

            if (revision < 2)
            {
                // Files from before revision 2 stored the old off default for transcripts.
                settings.LogChat = true;
            }

            settings.RenderDefaultsRevision = CurrentRenderDefaultsRevision;
        }

        private static ViewerSettings Sanitize(ViewerSettings settings)
        {
            MigrateRenderDefaults(settings);
            settings.GameControl ??= new GameControlSettings();
            settings.UrlRules = Services.UrlRules.Sanitize(settings.UrlRules);
            settings.WindowPlacements ??= [];
            settings.NearbySort = Math.Clamp(settings.NearbySort, 0, 4);
            settings.ChatAlertTexts = [.. ChatAlertMatcher.Clean(settings.ChatAlertTexts)];
            settings.HiddenChatTexts = [.. ChatAlertMatcher.Clean(settings.HiddenChatTexts)];
            settings.ProtectedFolders ??= [];
            settings.Keys ??= [];
            settings.WatchedRegions = [.. (settings.WatchedRegions ?? []).Where(static name => string.IsNullOrWhiteSpace(name) == false)];
            settings.UiScale = settings.UiScale > 0 ? settings.EffectiveUiScale : 0;
            settings.InterfaceFont = settings.InterfaceFont?.Trim() ?? string.Empty;
            settings.WorldChatLines = (WorldChatLineChoice)Math.Clamp((int)settings.WorldChatLines, 0, (int)WorldChatLineChoice.Everything);
            settings.ChatFontSize = settings.ChatFontSize > 0 ? Math.Clamp(settings.ChatFontSize, MinimumChatFontSize, MaximumChatFontSize) : 0;
            settings.SelfVoicingRate = Math.Clamp(settings.SelfVoicingRate, -10, 10);
            settings.SelfVoicingVolume = Math.Clamp(settings.SelfVoicingVolume, 0, 100);
            settings.NeighborRegionLimit = Math.Clamp(settings.NeighborRegionLimit, 0, 8);
            settings.WorldQualityLevel = Math.Clamp(settings.WorldQualityLevel, 0, 3);
            settings.WorldDoubleClickAction = Math.Clamp(settings.WorldDoubleClickAction, 0, 2);
            if (settings.WorldDrawDistance != 0)
            {
                settings.WorldDrawDistance = Math.Clamp(settings.WorldDrawDistance, 32, 1024);
            }
            if (settings.WorldMaximumFrameRate != 0)
            {
                settings.WorldMaximumFrameRate = Math.Clamp(settings.WorldMaximumFrameRate, 10, 360);
            }
            settings.WorldRenderScale = Math.Clamp(settings.WorldRenderScale, 0.5, 1.0);
            settings.WorldVolumeLodBias = Math.Clamp(settings.WorldVolumeLodBias, 0.5, 2.0);
            settings.WorldAvatarRenderModes ??= [];
            settings.WorldAvatarMaxAttachmentArea = Math.Clamp(settings.WorldAvatarMaxAttachmentArea, 0.0, 1_000_000.0);
            settings.WorldAvatarComplexityMode = (WorldAvatarComplexityMode)Math.Clamp((int)settings.WorldAvatarComplexityMode, 0, 2);
            settings.WorldEnvironmentTime = Math.Clamp(settings.WorldEnvironmentTime, 0, 4);
            settings.NetworkBandwidthKbps = Math.Clamp(settings.NetworkBandwidthKbps, 50, 10000);
            settings.ConnectionPort = settings.ConnectionPort is >= 1024 and <= 65535 ? settings.ConnectionPort : UsualConnectionPort;
            settings.SocksProxyHost ??= string.Empty;
            settings.ChatTranslationLanguage ??= string.Empty;
            settings.ChatTranslationAddress ??= string.Empty;
            settings.ChatTranslationRegion ??= string.Empty;
            settings.ChatTranslationService = Enum.IsDefined(settings.ChatTranslationService) ? settings.ChatTranslationService : ChatTranslationService.None;
            settings.SocksProxyUserName ??= string.Empty;
            settings.SocksProxyPort = settings.SocksProxyPort is > 0 and <= 65535 ? settings.SocksProxyPort : UsualSocksPort;
            settings.WindowWidth = Math.Clamp(settings.WindowWidth, 800, 10000);
            settings.WindowHeight = Math.Clamp(settings.WindowHeight, 600, 10000);
            settings.StartLocation = string.IsNullOrWhiteSpace(settings.StartLocation) ? "last" : settings.StartLocation.Trim();
            settings.RlvLoginLastLocation ??= [];
            settings.PersonLabels ??= [];
            settings.PeopleLists = Services.PeopleLists.Repair(settings.PeopleLists);
            settings.PeopleListColors ??= [];
            settings.InventorySearches = [.. (settings.InventorySearches ?? []).Where(static search => search is { Name.Length: > 0, Text: not null })];
            settings.RecentSearches = Services.RecentSearches.Repair(settings.RecentSearches);
            settings.NewScriptLsl ??= string.Empty;
            settings.NewScriptLua ??= string.Empty;
            settings.ExternalEditor ??= string.Empty;
            settings.EditorLinkPort = settings.EditorLinkPort is >= 1024 and <= 65535 ? settings.EditorLinkPort : EditorLink.EditorLinkServer.DefaultPort;
            settings.ScriptIncludeFolder ??= string.Empty;
            settings.HiddenObjects = [.. (settings.HiddenObjects ?? []).Where(entry => entry is { Parts: not null })];
            settings.SavedAccounts = [.. (settings.SavedAccounts ?? []).Where(static account => string.IsNullOrWhiteSpace(account?.Name) == false)];
            if (settings.SavedAccounts.Count == 0 && settings.RememberAccount && string.IsNullOrWhiteSpace(settings.AccountName) == false)
            {
                // Remembered before the form knew more than one account
                settings.SavedAccounts.Add(new SavedAccount(settings.AccountName, settings.RememberPassword ? settings.ProtectedPassword : null));
            }

            settings.CameraViews = [.. (settings.CameraViews ?? []).Where(static view => view?.IsUsable() == true)];
            settings.CameraView ??= string.Empty;
            settings.FilmRate = settings.FilmRate == 60 ? 60 : 30;
            settings.FilmFolder ??= string.Empty;
            settings.SnapshotFolder ??= string.Empty;
            settings.SnapshotFormat = Math.Clamp(settings.SnapshotFormat, 0, 2);
            settings.SnapshotQuality = Math.Clamp(settings.SnapshotQuality, 1, 100);
            settings.SnapshotWidth = Math.Clamp(settings.SnapshotWidth, 16, 7680);
            settings.SnapshotHeight = Math.Clamp(settings.SnapshotHeight, 16, 7680);
            settings.NightFromMinutes = Math.Clamp(settings.NightFromMinutes, 0, 1439);
            settings.NightToMinutes = Math.Clamp(settings.NightToMinutes, 0, 1439);
            settings.NightTheme = Enum.IsDefined(settings.NightTheme) ? settings.NightTheme : ViewerTheme.Dark;
            settings.FilmLapse = Math.Clamp(settings.FilmLapse, 0, 3600);
            settings.CameraPaths = [.. (settings.CameraPaths ?? []).Where(static path => path?.IsUsable() == true)];
            settings.TeleportAcceptList ??= string.Empty;
            settings.QuietGroups ??= [];
            settings.PausedGroups = (settings.PausedGroups ?? [])
                .Where(static pause => pause.Value > TrueTime.UtcNow)
                .ToDictionary();
            settings.ScriptLanguage ??= string.Empty;
            settings.MessageSounds &= MessageSounds.All;
            settings.NameTagTitles = Math.Clamp(settings.NameTagTitles, 0, 2);
            settings.MouselookSensitivity = double.IsFinite(settings.MouselookSensitivity) ? Math.Clamp(settings.MouselookSensitivity, 0.1, 5) : 1;
            settings.WorldHudSize = double.IsFinite(settings.WorldHudSize) ? Math.Clamp(settings.WorldHudSize, 0.5, 2) : 1;
            settings.WorldParticleLimit = Math.Clamp(settings.WorldParticleLimit, 0, 8192);
            settings.ViewAngle = double.IsFinite(settings.ViewAngle) ? Math.Clamp(settings.ViewAngle, 10, 170) : 60;
            settings.SignOutAfterAwayMinutes = settings.SignOutAfterAwayMinutes <= 0 ? 0 : Math.Clamp(settings.SignOutAfterAwayMinutes, 5, 1440);
            settings.QuietFromMinutes = Math.Clamp(settings.QuietFromMinutes, 0, 1439);
            settings.QuietToMinutes = Math.Clamp(settings.QuietToMinutes, 0, 1439);
            settings.ScriptCountJump = Math.Max(settings.ScriptCountJump, 0);
            settings.AwaySeconds = settings.AwaySeconds <= 0 ? 0 : Math.Clamp(settings.AwaySeconds, 60, 86400);
            settings.FloatingTextDistance = Math.Clamp(settings.FloatingTextDistance, 0, 256);
            settings.PayConfirmAbove = Math.Max(settings.PayConfirmAbove, PayChoices.NeverConfirm);
            settings.DiskCacheMegabytes = Math.Clamp(settings.DiskCacheMegabytes, 512, 262144);
            settings.LastSignedOut ??= [];
            settings.SignedOutFlying ??= [];
            settings.LastSeats = [.. (settings.LastSeats ?? []).Where(static seat => seat is { Name: not null, RegionName: not null })];
            settings.Timers = [.. (settings.Timers ?? []).Where(static timer => timer is { Text: not null }).Take(TimerReminder.MostReminders)];
            settings.GroupTagPlaces = [.. (settings.GroupTagPlaces ?? []).Where(static place => place is { GroupName: not null, RegionName: not null })];
            settings.GroupTagLoans = (settings.GroupTagLoans ?? []).Where(static loan => loan.Value is not null).ToDictionary();
            settings.PlaceSettings = [.. (settings.PlaceSettings ?? []).Where(Services.PlaceSettings.IsValid)];
            settings.PlaceLoans = (settings.PlaceLoans ?? []).Where(static loan => Enum.IsDefined(loan.Key)).ToDictionary();
            settings.BackgroundFrameRate = settings.BackgroundFrameRate <= 0 ? 0 : Math.Clamp(settings.BackgroundFrameRate, 5, 360);
            settings.MonthlyDataLimitGigabytes = Math.Clamp(settings.MonthlyDataLimitGigabytes, 0, 100_000);
            settings.DataLimitWarned ??= string.Empty;
            settings.SaveData = Enum.IsDefined(settings.SaveData) ? settings.SaveData : SaveDataChoice.WhenNeeded;
            settings.SideButtonChanges ??= [];
            settings.TimedBlocks = [.. (settings.TimedBlocks ?? []).Where(static block => block is { Name: not null } && block.AgentId != Guid.Empty)];
            settings.BatteryFrameRate = settings.BatteryFrameRate <= 0 ? 0 : Math.Clamp(settings.BatteryFrameRate, 10, 360);
            settings.PinnedChats = [.. (settings.PinnedChats ?? []).Where(static chat => chat is not null && chat.TargetId != Guid.Empty)];
            settings.UnsavedChats = [.. (settings.UnsavedChats ?? []).Where(static chat => chat is not null)];
            settings.KeepChatsDays = Math.Clamp(settings.KeepChatsDays, 0, 36_500);
            settings.OpenChats = [.. (settings.OpenChats ?? []).Where(static chat => chat is not null && chat.TargetId != Guid.Empty)];
            settings.ChatDrafts = [.. (settings.ChatDrafts ?? []).Where(static draft => draft is { Text: not null })];
            settings.NewObjects = (settings.NewObjects ?? new NewObjectDefaults()).Checked();
            settings.MusicStations = [.. (settings.MusicStations ?? []).Where(static station => station is { Name: not null, Url: not null })];
            settings.SilencedSounds = [.. (settings.SilencedSounds ?? []).Where(static sound => sound is not null && sound.Id != Guid.Empty)
                .Select(static sound => sound with { Percent = Math.Clamp(sound.Percent, 0, 99) })];
            settings.NewAccountDays = Math.Clamp(settings.NewAccountDays, 0, 365);
            settings.ArrivalAlertRange = (ArrivalAlertRange)Math.Clamp((int)settings.ArrivalAlertRange, 0, (int)ArrivalAlertRange.Region);
            settings.AutoResponseText ??= string.Empty;
            settings.LightColors = ViewerColorPalette.Fill(settings.LightColors, ViewerColorPalette.CreateLight());
            settings.DarkColors = ViewerColorPalette.Fill(settings.DarkColors, ViewerColorPalette.CreateDark());
            settings.HighContrastColors = ViewerColorPalette.Fill(settings.HighContrastColors, ViewerColorPalette.CreateHighContrast());
            settings.CustomColors = ViewerColorPalette.Fill(settings.CustomColors, ViewerColorPalette.CreateCustom());
            return settings;
        }
    }
}

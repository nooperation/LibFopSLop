using System.Diagnostics;
using System.Text.Json;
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
        };

        // Account
        public string AccountName { get; set; } = string.Empty;
        public string StartLocation { get; set; } = "last";
        public bool RememberAccount { get; set; } = true;
        public bool RememberPassword { get; set; }
        public string? ProtectedPassword { get; set; }

        // Appearance
        public ViewerTheme Theme { get; set; } = ViewerTheme.System;

        /// <summary>Per-theme colour sets. A theme selected in Preferences applies its own palette.</summary>
        public ViewerColorPalette LightColors { get; set; } = ViewerColorPalette.CreateLight();
        public ViewerColorPalette DarkColors { get; set; } = ViewerColorPalette.CreateDark();
        public ViewerColorPalette HighContrastColors { get; set; } = ViewerColorPalette.CreateHighContrast();
        public ViewerColorPalette CustomColors { get; set; } = ViewerColorPalette.CreateCustom();
        public ViewerNameFormat NameFormat { get; set; } = ViewerNameFormat.DisplayNameWithUsername;
        public double UiScale { get; set; } = 1.0;
        public bool ShowTimestamps { get; set; } = true;
        public bool Use24HourClock { get; set; }
        public bool ShowSeconds { get; set; }
        public bool AutoScrollTranscript { get; set; } = true;

        /// <summary>Official ShowScriptErrors: show your own objects' debug-channel messages at all (default on).</summary>
        public bool ShowScriptErrors { get; set; } = true;

        /// <summary>
        /// Official ShowScriptErrorsLocation 1 (the default): your script errors go to the Script Debug window with an icon over
        /// the object; false (location 0) shows them in nearby chat.
        /// </summary>
        public bool ScriptErrorsInWindow { get; set; } = true;
        public double WindowWidth { get; set; } = 1180;
        public double WindowHeight { get; set; } = 760;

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

        /// <summary>
        /// HUD-only World view for text-client use: the World tab draws only the worn HUD attachments, and world
        /// meshes, textures and avatar animation are not loaded. Set it before opening the tab on a weak machine.
        /// </summary>
        public bool WorldHudOnly { get; set; }

        /// <summary>
        /// Lite mode for weak machines and small screens: a deliberately non-official render path (clustered avatar
        /// attachments, avatar triangle/draw budgets with depth impostor cards, a coarser small-object cull) plus the
        /// graphics bundle of <see cref="GraphicsPresetStore.LiteValues"/>. See docs/viewer.md, "Lite mode".
        /// </summary>
        public bool WorldLiteMode { get; set; }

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

        /// <summary>Official UseChatBubbles (default off): nearby chat and the typing "..." under name tags.</summary>
        public bool WorldUseChatBubbles { get; set; }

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

        /// <summary>The official "sunbeacon" setting: a 50 m marker toward the sun (default off).</summary>
        public bool WorldSunBeacon { get; set; }

        /// <summary>The official "moonbeacon" setting: a 50 m marker toward the moon (default off).</summary>
        public bool WorldMoonBeacon { get; set; }

        /// <summary>The official RenderLightRadius setting (default off): show selected lights' radius.</summary>
        public bool WorldShowLightRadius { get; set; }

        /// <summary>The official ShowSelectionBeam preference (default on): grab beam dots.</summary>
        public bool WorldShowSelectionBeam { get; set; } = true;

        /// <summary>LSLFindCaseInsensitivity (default off): the script editor's Search / Replace ignores case.</summary>
        public bool LslFindCaseInsensitive { get; set; }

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

        /// <summary>Camera view preset: 0 Rear (default), 1 Front, 2 Side (official CameraPreset).</summary>
        public int CameraPreset { get; set; }

        // Chat
        public bool SendTypingIndicators { get; set; } = true;
        /// <summary>
        /// Keep nearby/IM transcripts and the conversation log on disk. On by default, as the official per-account
        /// defaults are (<c>KeepConversationLogTranscripts</c> 2, <c>LogNearbyChat</c> 1).
        /// </summary>
        public bool LogChat { get; set; } = true;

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
        public bool MuteMedia { get; set; }
        public bool MuteWhenMinimized { get; set; }
        public bool EnableGestureSounds { get; set; } = true;
        public bool EnableCollisionSounds { get; set; } = true;

        /// <summary>PlaySoundNewConversation (default on): a new incoming conversation plays UISndNewIncomingIMSession.</summary>
        public bool PlaySoundNewConversation { get; set; } = true;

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

        /// <summary>Remembered answers about addresses that residents, objects and parcels supply (UF1).</summary>
        public List<UrlRule> UrlRules { get; set; } = [];

        /// <summary>Ask before a clicked web link opens (LS4). A link with a warning always asks.</summary>
        public bool ConfirmWebLinks { get; set; } = true;

        /// <summary>MediaSoundsEarLocation: 0 camera (default), 1 avatar.</summary>
        public int MediaSoundsEarLocation { get; set; }

        // Voice (settings.xml EnableVoiceChat 1, AudioLevelVoice 0.5, MuteVoice 0, VoiceEarLocation 0)
        public bool EnableVoiceChat { get; set; } = true;
        public double AudioLevelVoice { get; set; } = 0.5;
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

        [JsonIgnore]
        public string ResolvedChatLogDirectory =>
            string.IsNullOrWhiteSpace(ChatLogDirectory)
                ? ViewerPaths.LogsDirectory(PathAccountName)
                : ChatLogDirectory;

        public static ViewerSettings Load()
        {
            try
            {
                var path = File.Exists(SettingsPath)
                    ? SettingsPath
                    : File.Exists(ViewerPaths.LegacySettingsPath) ? ViewerPaths.LegacySettingsPath : null;
                if (path is null)
                {
                    return new ViewerSettings();
                }

                var json = File.ReadAllText(path);
                var settings = JsonSerializer.Deserialize<ViewerSettings>(json, SerializerOptions);
                return settings is null ? new ViewerSettings() : Sanitize(settings);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                Debug.WriteLine($"Could not read viewer settings: {exception}");
                return new ViewerSettings();
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                RenderDefaultsRevision = CurrentRenderDefaultsRevision;
                var json = JsonSerializer.Serialize(this, SerializerOptions);
                var temporary = SettingsPath + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, SettingsPath, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"Could not write viewer settings: {exception}");
            }
        }

        public double EffectiveUiScale => Math.Clamp(UiScale, 0.8, 2.5);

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
            settings.ChatAlertTexts = [.. ChatAlertMatcher.Clean(settings.ChatAlertTexts)];
            settings.UiScale = settings.EffectiveUiScale;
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
            settings.WindowWidth = Math.Clamp(settings.WindowWidth, 800, 10000);
            settings.WindowHeight = Math.Clamp(settings.WindowHeight, 600, 10000);
            settings.StartLocation = string.IsNullOrWhiteSpace(settings.StartLocation) ? "last" : settings.StartLocation.Trim();
            settings.RlvLoginLastLocation ??= [];
            settings.LightColors = ViewerColorPalette.Fill(settings.LightColors, ViewerColorPalette.CreateLight());
            settings.DarkColors = ViewerColorPalette.Fill(settings.DarkColors, ViewerColorPalette.CreateDark());
            settings.HighContrastColors = ViewerColorPalette.Fill(settings.HighContrastColors, ViewerColorPalette.CreateHighContrast());
            settings.CustomColors = ViewerColorPalette.Fill(settings.CustomColors, ViewerColorPalette.CreateCustom());
            return settings;
        }
    }
}

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public partial class WorldViewport
    {
        /// <summary>Draw the floating display-name/username tags above other residents.</summary>
        public static readonly StyledProperty<bool> ShowNameTagsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowNameTags), true);

        /// <summary>
        /// Which avatars may show a tag, given their distance from your own avatar in metres; null shows every tag.
        /// RLV <c>@shownametags</c> sets it (RlvActions::canShowNameTag).
        /// </summary>
        public static readonly StyledProperty<Func<Guid, float, bool>?> NameTagPermitProperty =
            AvaloniaProperty.Register<WorldViewport, Func<Guid, float, bool>?>(nameof(NameTagPermit));

        /// <summary>Which objects may be clicked, for the hover cursor; null allows all (RLV <c>@touch*</c>, <c>@sit</c>).</summary>
        public static readonly StyledProperty<Func<Guid, bool>?> ClickPassThroughProperty =
            AvaloniaProperty.Register<WorldViewport, Func<Guid, bool>?>(nameof(ClickPassThrough));

        public static readonly StyledProperty<Func<Guid, bool, bool>?> ClickPermitProperty =
            AvaloniaProperty.Register<WorldViewport, Func<Guid, bool, bool>?>(nameof(ClickPermit));

        /// <summary>Floating texts RLV hides (<c>@showhovertext*</c>); null shows them all.</summary>
        public static readonly StyledProperty<WorldHoverTextFilter?> HoverTextFilterProperty =
            AvaloniaProperty.Register<WorldViewport, WorldHoverTextFilter?>(nameof(HoverTextFilter));

        /// <summary>LLHUDText's own fade distance and range (llhudtext.cpp:97).</summary>
        public const double UsualFloatingTextDistance = 8;
        private const float FloatingTextFadeRange = 4f;

        public static readonly StyledProperty<double> FloatingTextDistanceProperty =
            AvaloniaProperty.Register<WorldViewport, double>(nameof(FloatingTextDistance), UsualFloatingTextDistance);

        /// <summary>Metres at which the floating text of objects starts to fade; 0 shows it on HUDs only.</summary>
        public double FloatingTextDistance
        {
            get => GetValue(FloatingTextDistanceProperty);
            set => SetValue(FloatingTextDistanceProperty, value);
        }

        public WorldHoverTextFilter? HoverTextFilter
        {
            get => GetValue(HoverTextFilterProperty);
            set => SetValue(HoverTextFilterProperty, value);
        }

        /// <summary>Id-to-name snapshot the name-tag pass queries; supplied by the roster view model.</summary>
        public static readonly StyledProperty<WorldAvatarNameTagDirectory?> NameTagDirectoryProperty =
            AvaloniaProperty.Register<WorldViewport, WorldAvatarNameTagDirectory?>(nameof(NameTagDirectory));

        // The bitmap already carries the bubble and text, so the tag pass needs one texture, one
        // program and a small dynamic buffer of screen-space quads.
        private uint _nameTagProgram;        private int _nameTagViewportLocation = -1;
        private int _nameTagTextureLocation = -1;
        private int _nameTagAlphaLocation = -1;
        private int _nameTagDepthLocation = -1;
        private int _nameTagDepthTestLocation = -1;
        private int _nameTagSceneDepthLocation = -1;
        private uint _nameTagVertexArray;
        private uint _nameTagVertexBuffer;
        private bool _nameTagShaderFailed;
        private long _nameTagLastPruneTimestamp;
        private long _nameTagRasterRetryAfter;
        private float[] _nameTagVertexData = [];
        private readonly Dictionary<Guid, NameTagTexture> _nameTagTextures = [];
        private readonly List<WorldSceneObject> _nameTagAvatars = [];

        // Those of them near enough for a tag, the own one and all with a voice dot. The others are not measured
        private readonly List<WorldSceneObject> _nameTagNear = [];
        private readonly HashSet<Guid> _nameTagNearIds = [];
        private readonly List<(Guid AvatarId, int Slot)> _nameTagHeadSlots = [];
        // Avatars plus their worn linksets, used only to find head attachments. Walking every worn prim under
        // the scene lock each frame cost about 1.4 ms (Debug) with 17 avatars, so the forest is re-captured
        // at most every NameTagForestRefreshSeconds or when the skin layout changes; head heights are
        // still resolved per frame from the current palette.
        private readonly List<WorldSceneObject> _nameTagForest = [];
        private long _nameTagForestCapturedAt;
        // The forest (avatars and every worn object) only feeds the head-height anchors; per-frame avatar
        // positions come from CaptureAvatarRoots. At crowded-region frame rates 0.1 s meant every frame.
        private const double NameTagForestRefreshSeconds = 0.5;
        private readonly List<WorldSceneObject> _hoverTextCandidates = [];
        private readonly List<NameTagDrawItem> _nameTagDrawItems = [];
        private readonly Dictionary<Guid, int> _nameTagRigidSlots = [];
        private readonly Dictionary<Guid, float> _nameTagHeadHeights = [];
        // Skeleton-derived tag anchors (head joint + 0.17 x body height above the root) for avatars with no measured
        // rigid head attachment: LLVOAvatar::idleCalcNameTagPosition (llvoavatar.cpp:3965-3981) with
        // NAMETAG_VERT_OFFSET_WEIGHT (:206) and computeBodySize's height (:5173-5180).
        private readonly Dictionary<Guid, float> _nameTagJointAnchors = [];
        private static readonly int s_nameTagHeadJoint = Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mHead");
        private static readonly int s_nameTagSkullJoint = Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mSkull");
        private static readonly int s_nameTagFootJoint = Character.SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf("mFootLeft");
        private const float NameTagVerticalOffsetWeight = 0.17f;
        private WorldSkinLayout? _nameTagRigidSlotLayout;
        // llSetText hover text shares the tag program, VAO and draw list. The object list is rebuilt
        // only when the scene revision/generation changes; the textures are keyed by text + color.
        private readonly Dictionary<(string Text, uint Color), NameTagTexture> _hoverTextTextures = [];
        private readonly List<Guid> _hoverTextObjectIds = [];
        private long _hoverTextRevision = -1;
        private long _hoverTextGeneration = -1;
        private long _hoverTextScanTimestamp;
        private bool _hoverTextVisible = true;

        /// <summary>
        /// Draws llSetText hover text above objects (LLViewerObject::updateText anchor: render
        /// position + scale.z * 0.6, LLHUDText's 8 m fade distance and 4 m fade range). Toggled by the
        /// diagnostics <c>hoverText</c> action; HUD/worn attachments are skipped.
        /// </summary>
        public bool ShowHoverText
        {
            get => _hoverTextVisible;
            set
            {
                if (_hoverTextVisible == value)
                {
                    return;
                }

                _hoverTextVisible = value;
                RequestNextFrameRendering();
            }
        }

        private bool _nameTagDepthTesting = true;

        /// <summary>
        /// Depth-tests tags and hover text against the scene like the official HUD passes
        /// (llhudnametag.cpp:294-308, llhudtext.cpp:100-107); on by default. The diagnostics
        /// <c>nameTagDepth</c> action turns it off to A/B occlusion in captures.
        /// </summary>
        public bool NameTagDepthTesting
        {
            get => _nameTagDepthTesting;
            set
            {
                if (_nameTagDepthTesting == value)
                {
                    return;
                }

                _nameTagDepthTesting = value;
                RequestNextFrameRendering();
            }
        }

        private bool _chatBubblesVisible = true;

        /// <summary>
        /// Draws nearby-chat bubble lines below the name tags (LLVOAvatar's mChats). Toggled by the
        /// diagnostics <c>chatBubbles</c> action; bubbles and the typing "..." come from the chat
        /// view model's <see cref="ChatBubbleDirectory"/>.
        /// </summary>
        public bool ShowChatBubbles
        {
            get => _chatBubblesVisible;
            set
            {
                if (_chatBubblesVisible == value)
                {
                    return;
                }

                _chatBubblesVisible = value;
                RequestNextFrameRendering();
            }
        }

        public bool ShowNameTags
        {
            get => GetValue(ShowNameTagsProperty);
            set => SetValue(ShowNameTagsProperty, value);
        }

        /// <summary>
        /// AvatarNameTagMode "Show briefly": a tag shows for RenderNameShowTime after its avatar becomes visible,
        /// then fades out. The timer restarts while the avatar is out of view and when its tag text changes
        /// (llvoavatar.cpp:3921, 4970-4974).
        /// </summary>
        public static readonly StyledProperty<bool> BriefNameTagsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(BriefNameTags));

        public bool BriefNameTags
        {
            get => GetValue(BriefNameTagsProperty);
            set => SetValue(BriefNameTagsProperty, value);
        }

        /// <summary>Adds the whole metres between the agent and each resident to the resident's tag. This client's addition.</summary>
        public static readonly StyledProperty<bool> ShowNameTagDistanceProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowNameTagDistance));

        public bool ShowNameTagDistance
        {
            get => GetValue(ShowNameTagDistanceProperty);
            set => SetValue(ShowNameTagDistanceProperty, value);
        }

        // "Show briefly" timers: when each avatar's tag became visible, the frame it was last visible in, and the
        // tag it showed (a new tag instance means a renamed or retitled avatar, which restarts the timer).
        private readonly Dictionary<Guid, (long Start, long Frame, WorldAvatarNameTag Tag)> _nameTagVisibleSince = [];
        private readonly List<Guid> _nameTagVisibleStale = [];
        private long _nameTagVisibleFrame;

        /// <summary>Diagnostics: avatars with a running "Show briefly" timer.</summary>
        internal int BriefNameTagTimers => _nameTagVisibleSince.Count;

        /// <summary>Diagnostics: avatar name tags laid out in the last tag pass (alpha above the draw cutoff).</summary>
        internal int NameTagsDrawn { get; private set; }

        private double NameTagSecondsVisible(Guid avatarId, WorldAvatarNameTag tag, long now)
        {
            if (_snapshotFrame)
            {
                // A snapshot shows the tags as they are on screen; it neither starts nor ends a timer.
                return _nameTagVisibleSince.TryGetValue(avatarId, out var shown) && shown.Tag.Equals(tag)
                    ? Stopwatch.GetElapsedTime(shown.Start, now).TotalSeconds
                    : 0;
            }

            if (_nameTagVisibleSince.TryGetValue(avatarId, out var entry) == false
                || entry.Frame < _nameTagVisibleFrame - 1
                || entry.Tag.Equals(tag) == false)
            {
                entry = (now, _nameTagVisibleFrame, tag);
            }

            _nameTagVisibleSince[avatarId] = (entry.Start, _nameTagVisibleFrame, tag);
            return Stopwatch.GetElapsedTime(entry.Start, now).TotalSeconds;
        }

        /// <summary>Drops the timers of avatars not visible this frame, so they restart when seen again.</summary>
        private void SweepNameTagTimers()
        {
            if (_nameTagVisibleSince.Count == 0 || _snapshotFrame)
            {
                return;
            }

            var stale = _nameTagVisibleStale;
            stale.Clear();
            foreach (var (avatarId, entry) in _nameTagVisibleSince)
            {
                if (entry.Frame != _nameTagVisibleFrame)
                {
                    stale.Add(avatarId);
                }
            }

            foreach (var avatarId in stale)
            {
                _nameTagVisibleSince.Remove(avatarId);
            }

            stale.Clear();
        }

        /// <summary>Objects interaction picks pass through, like the "Ignore" click action.</summary>
        public Func<Guid, bool>? ClickPassThrough
        {
            get => GetValue(ClickPassThroughProperty);
            set => SetValue(ClickPassThroughProperty, value);
        }

        /// <summary>Called with the object and whether a click sits on it rather than touching it.</summary>
        public Func<Guid, bool, bool>? ClickPermit
        {
            get => GetValue(ClickPermitProperty);
            set => SetValue(ClickPermitProperty, value);
        }

        public Func<Guid, float, bool>? NameTagPermit
        {
            get => GetValue(NameTagPermitProperty);
            set => SetValue(NameTagPermitProperty, value);
        }

        public WorldAvatarNameTagDirectory? NameTagDirectory
        {
            get => GetValue(NameTagDirectoryProperty);
            set => SetValue(NameTagDirectoryProperty, value);
        }

        /// <summary>Nearby-chat bubbles to draw below the name tags; supplied by the chat view model.</summary>
        public static readonly StyledProperty<WorldAvatarChatBubbleDirectory?> ChatBubbleDirectoryProperty =
            AvaloniaProperty.Register<WorldViewport, WorldAvatarChatBubbleDirectory?>(nameof(ChatBubbleDirectory));

        public WorldAvatarChatBubbleDirectory? ChatBubbleDirectory
        {
            get => GetValue(ChatBubbleDirectoryProperty);
            set => SetValue(ChatBubbleDirectoryProperty, value);
        }

        /// <summary>
        /// Anchors each posed avatar's tag at its published head joint plus the official body-size ellipsoid offset.
        /// The fixed 1.95 m full-geometry guess sat about a metre above a typical head, and the self avatar is never in
        /// the remote palette the rigid head measurement reads, so its tag always used that guess.
        /// </summary>
        /// <summary>Whether avatars too far away for a tag are passed over; off for a comparison (<c>nameTags near=false</c>).</summary>
        internal bool NameTagsNearOnly { get; set; } = true;

        /// <summary>
        /// Picks the avatars whose tag may show. With a chat bubble the distance does not decide (it is held at the edge of the
        /// view), the timers of "Show briefly" run at any distance, and one that sits has a position relative to its seat.
        /// </summary>
        private void SelectNearNameTags(List<WorldSceneObject> avatars, Vector3 eye, Guid selfId, bool voiceDotsLive)
        {
            _nameTagNear.Clear();
            _nameTagNearIds.Clear();
            if (voiceDotsLive && VoiceIndicators is { } indicators)
            {
                indicators.CopyTo(_voiceDotFrame);
            }
            else
            {
                _voiceDotFrame.Clear();
            }

            var takesAll = NameTagsNearOnly == false || BriefNameTags || (ShowChatBubbles && ChatBubbleDirectory is { Count: > 0 });
            foreach (var avatar in avatars)
            {
                if (takesAll == false
                    && avatar.ParentLocalId == 0
                    && avatar.Id != selfId
                    && Vector3.DistanceSquared(avatar.Position, eye) > WorldAvatarNameTagLayout.ReachMeters * WorldAvatarNameTagLayout.ReachMeters
                    && _voiceDotFrame.ContainsKey(avatar.Id) == false)
                {
                    continue;
                }

                _nameTagNear.Add(avatar);
                _nameTagNearIds.Add(avatar.Id);
            }
        }

        private void ResolveNameTagJointAnchors(WorldScene scene, List<WorldSceneObject> avatars)
        {
            _nameTagJointAnchors.Clear();
            if (s_nameTagHeadJoint < 0 || s_nameTagFootJoint < 0)
            {
                return;
            }

            try
            {
                ResolveNameTagJointAnchorsCore(scene, avatars);
            }
            finally
            {
                // While RLV @showself leaves the own avatar undrawn it has no skin pose; its tag keeps the last measured
                // anchor instead of jumping to the fixed full-height guess.
                var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
                if (selfId != Guid.Empty)
                {
                    if (_nameTagJointAnchors.TryGetValue(selfId, out var selfAnchor))
                    {
                        _lastSelfNameTagAnchor = selfAnchor;
                    }
                    else if (SelfAvatarHidden && _lastSelfNameTagAnchor > 0f)
                    {
                        _nameTagJointAnchors[selfId] = _lastSelfNameTagAnchor;
                    }
                }
            }
        }

        private float _lastSelfNameTagAnchor;

        private void ResolveNameTagJointAnchorsCore(WorldScene scene, List<WorldSceneObject> avatars)
        {

            lock (scene.AvatarSkinFrameLock)
            {
                var poses = scene.CaptureAvatarSkinFrame().Poses;
                if (poses.Count == 0)
                {
                    return;
                }

                foreach (var avatar in avatars)
                {
                    if (poses.TryGetValue(avatar.Id, out var pose) == false
                        || pose.WorldMatrices.Length <= Math.Max(s_nameTagHeadJoint, Math.Max(s_nameTagFootJoint, s_nameTagSkullJoint))
                        || (_remoteSkin.State.TryGetRootMatrix(avatar.Id, out var root) == false
                            && _selfSkin.State.TryGetRootMatrix(avatar.Id, out root) == false))
                    {
                        continue;
                    }

                    var head = pose.WorldMatrices[s_nameTagHeadJoint].Translation;
                    var skull = s_nameTagSkullJoint >= 0
                        ? (pose.WorldMatrices[s_nameTagSkullJoint].Translation - head).Length()
                        : 0.08f;
                    var bodyHeight = (head.Z - pose.WorldMatrices[s_nameTagFootJoint].Translation.Z) + (MathF.Sqrt(2f) * skull);
                    var headAboveRoot = Vector3.TransformNormal(head, root).Z;
                    var anchor = headAboveRoot + (NameTagVerticalOffsetWeight * bodyHeight);
                    if (float.IsFinite(anchor) && anchor > 0.1f && anchor < 8f)
                    {
                        _nameTagJointAnchors[avatar.Id] = anchor;
                    }
                }
            }
        }

        private sealed class NameTagTexture
        {
            public uint Handle { get; init; }

            public int Width { get; init; }

            public int Height { get; init; }

            public string PrimaryLine { get; init; } = string.Empty;

            public string SecondaryLine { get; init; } = string.Empty;

            public string StatusLine { get; init; } = string.Empty;

            public string TitleLine { get; init; } = string.Empty;

            public uint? NameRgb { get; init; }

            public double PixelScale { get; init; }

            public long LastUsed { get; set; }
        }

        private readonly record struct NameTagDrawItem(
            Guid SourceId,
            uint Texture,
            float X,
            float Y,
            float Width,
            float Height,
            float Alpha,
            float Distance,
            float WindowDepth,
            bool DepthTest);

        /// <summary>One name tag before overlap avoidance: its rectangle (left, top, width, height) at zero offset.</summary>
        private readonly record struct NameTagLayout(
            Guid AvatarId,
            uint Texture,
            Vector4 Rect,
            float Alpha,
            float Distance,
            float WindowDepth,
            bool DepthTest,
            uint BubbleTexture,
            float BubbleWidth,
            float BubbleHeight,
            float BubbleFade);

        private readonly List<NameTagLayout> _nameTagLayouts = [];
        // Per-avatar eased screen offsets (LLHUDNameTag::mPositionOffset) with the layout frame that
        // last used them, so offsets of avatars no longer tagged can be dropped.
        private readonly Dictionary<Guid, (Vector2 Offset, long Frame)> _nameTagOffsets = [];
        private readonly List<Guid> _nameTagStaleOffsets = [];
        private Vector4[] _nameTagRectScratch = [];
        private Vector2[] _nameTagTargetScratch = [];
        private long _nameTagLastLayoutTimestamp;
        private Vector3 _nameTagLastLayoutCamera;
        private long _nameTagLayoutFrame;
        // Hover text: the wearing avatar of each scanned object (Guid.Empty when not worn), parallel
        // to _hoverTextObjectIds, and the local-id index the scan builds to find it.
        private readonly List<Guid> _hoverTextWearerIds = [];

        // Texts too far away to show, by the same index: not looked at again until the camera could have come near
        private readonly List<HoverTextRest> _hoverTextRests = [];
        // Own HUD attachments with hover text and their HUD attachment point (LLHUDText::renderAllHUD).
        private readonly List<(Guid ObjectId, byte Point)> _hoverTextHudIds = [];
        private readonly Dictionary<uint, WorldSceneObject> _hoverTextObjectsByLocalId = [];

        /// <summary>GLSL for the screen-space name-tag pass, with the same dialect fallbacks as the sky pass.</summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetNameTagShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec2 aPosition;
                in vec2 aTextureCoordinate;
                uniform vec2 uViewportSize;
                uniform float uTagDepth;
                out vec2 vTextureCoordinate;
                out vec2 vScreenUv;
                void main()
                {
                    vec2 normalized = vec2(
                        aPosition.x / uViewportSize.x * 2.0 - 1.0,
                        1.0 - aPosition.y / uViewportSize.y * 2.0);
                    // uTagDepth is the anchor's window depth in [0, 1]; the fixed-function path
                    // depth-tests the quad against the backbuffer when no scene-depth texture is
                    // available, and the sampled path ignores z because depth testing is off.
                    gl_Position = vec4(normalized, uTagDepth * 2.0 - 1.0, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                    // Normalized framebuffer coordinates for the scene-depth lookup (the depth
                    // target shares the framebuffer's bottom-left origin).
                    vScreenUv = normalized * 0.5 + 0.5;
                }
                """;
            const string ModernFragment = """
                uniform sampler2D uTagTexture;
                uniform sampler2D uSceneDepth;
                uniform float uAlpha;
                uniform float uDepthTest;
                in vec2 vTextureCoordinate;
                in vec2 vScreenUv;
                out vec4 outputColor;
                void main()
                {
                    // The official HUD passes depth-test tags and hover text against the scene
                    // (llhudnametag.cpp:294-308, llhudtext.cpp:100-107). The HUD draws after the
                    // scene resolves to the backbuffer, so its depth attachment is gone; sample
                    // the scene target's depth instead. Every fragment of a camera-facing quad
                    // shares the anchor depth, which is also gl_FragCoord.z (the vertex shader
                    // wrote it). The 16-bit target needs a small bias so a tag anchored just
                    // above a head is not eaten by quantization.
                    if (uDepthTest > 0.5)
                    {
                        float sceneDepth = texture(uSceneDepth, vScreenUv).r;
                        if (sceneDepth < gl_FragCoord.z - 0.00003)
                        {
                            discard;
                        }
                    }
                    // The bitmap is premultiplied alpha; scaling the whole vector fades it correctly.
                    outputColor = texture(uTagTexture, vTextureCoordinate) * uAlpha;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec2 aPosition;
                attribute vec2 aTextureCoordinate;
                uniform vec2 uViewportSize;
                uniform float uTagDepth;
                varying vec2 vTextureCoordinate;
                varying vec2 vScreenUv;
                void main()
                {
                    vec2 normalized = vec2(
                        aPosition.x / uViewportSize.x * 2.0 - 1.0,
                        1.0 - aPosition.y / uViewportSize.y * 2.0);
                    gl_Position = vec4(normalized, uTagDepth * 2.0 - 1.0, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                    vScreenUv = normalized * 0.5 + 0.5;
                }
                """;
            const string CompatibilityFragment = """
                uniform sampler2D uTagTexture;
                uniform sampler2D uSceneDepth;
                uniform float uAlpha;
                uniform float uDepthTest;
                varying vec2 vTextureCoordinate;
                varying vec2 vScreenUv;
                void main()
                {
                    if (uDepthTest > 0.5)
                    {
                        float sceneDepth = texture2D(uSceneDepth, vScreenUv).r;
                        if (sceneDepth < gl_FragCoord.z - 0.00003)
                        {
                            discard;
                        }
                    }
                    gl_FragColor = texture2D(uTagTexture, vTextureCoordinate) * uAlpha;
                }
                """;

            var shaderSources = new List<(string Name, string VertexShader, string FragmentShader)>();
            if (profileType == GlProfileType.OpenGLES)
            {
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment));
            shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
            shaderSources.Add(("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment));
            shaderSources.Add(("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment));
            return shaderSources;
        }

        /// <summary>
        /// Draws one billboarded quad per remote resident after the HUD pass: the display name in
        /// pale green over the smaller username line inside a translucent rounded bubble. The quad
        /// tracks the avatar's presented (dead-reckoned) head, keeps the bitmap's fixed pixel size
        /// (LLHUDNameTag), is pushed toward the camera by the avatar's radius, and fades like
        /// LLHUDText: full to the official 20 m tag distance (40 m while chat is shown), linearly to
        /// zero over 5 m, with the avatar's apparent-angle ramp on top. Overlapping tags are pushed
        /// apart while the camera is still and every tag stays inside the view. The self avatar gets
        /// a tag in third person and loses it in mouselook; behind-camera tags are skipped.
        /// Tags and hover text are depth-tested against the scene like the official HUD passes
        /// (llhudnametag.cpp:294-308, llhudtext.cpp:100-107): with a scene target the drawer samples
        /// its depth texture; without one (Low quality renders straight to the backbuffer) it falls
        /// back to a fixed-function depth test against that buffer. A tag whose resident is below
        /// the water while the camera is above it renders over the water (NametagOverWater).
        /// </summary>
        private void DrawNameTags(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight, bool sceneDepthAvailable)
        {
            var iconsLive = HasLiveScriptErrorIcons(Stopwatch.GetTimestamp());
            var drawInfoLive = HasAvatarDrawInfo;
            var voiceDotsLive = HasVoiceDots;
            if (((ShowNameTags == false && ShowHoverText == false) && voiceDotsLive == false && _debugBeacons.Count == 0 && _snapGuideLabels.Count == 0 && iconsLive == false && drawInfoLive == false && TrackerBeacon is null)
                || pixelWidth <= 0
                || pixelHeight <= 0)
            {
                _scriptErrorIconRects.Clear();
                return;
            }

            var directory = NameTagDirectory;
            var hiddenAvatars = HiddenAvatars;
            var scene = Scene;
            var camera = Camera;
            if (scene is null
                || camera is null
                || _renderedViewProjection is not { } viewProjection)
            {
                return;
            }

            var cameraPose = camera.CapturePose();
            var cameraRender = SecondLifeCoordinates.ToRenderPosition(cameraPose.Eye);
            var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
            // Fresh avatar records every frame (the self tag uses the raw position); the attachment forest
            // is refreshed on a short cadence or when the skin layout changes.
            var avatars = _nameTagAvatars;
            scene.CaptureAvatarRoots(avatars);
            SelectNearNameTags(avatars, cameraPose.Eye, selfId, voiceDotsLive);
            var forestNow = Stopwatch.GetTimestamp();
            var layoutChanged = ReferenceEquals(_remoteSkin.State.Layout, _nameTagRigidSlotLayout) == false;
            var forestDue = layoutChanged
                || _nameTagForestCapturedAt == 0
                || Stopwatch.GetElapsedTime(_nameTagForestCapturedAt, forestNow).TotalSeconds >= NameTagForestRefreshSeconds;
            if (forestDue)
            {
                scene.CaptureAvatarForest(_nameTagForest);
                _nameTagForestCapturedAt = forestNow;
            }

            if (layoutChanged)
            {
                if (_remoteSkin.State.Layout is { } rigidLayout)
                {
                    WorldAvatarNameTagAnchorResolver.BuildRigidSlotIndex(rigidLayout, _nameTagRigidSlots);
                }
                else
                {
                    _nameTagRigidSlots.Clear();
                }

                _nameTagRigidSlotLayout = _remoteSkin.State.Layout;
            }

            if (forestDue)
            {
                WorldAvatarNameTagAnchorResolver.BuildHeadSlots(_nameTagForest, _nameTagRigidSlots, _nameTagHeadSlots);
                _nameTagForest.Clear();
            }

            WorldAvatarNameTagAnchorResolver.ResolveHeadHeights(_nameTagHeadSlots, _remoteSkin.State, _nameTagNearIds, _nameTagHeadHeights);
            ResolveNameTagJointAnchors(scene, _nameTagNear);
            var pixelScale = Bounds.Width > 0.5 ? pixelWidth / (float)Bounds.Width : 1f;
            var now = Stopwatch.GetTimestamp();
            if (now < _nameTagRasterRetryAfter)
            {
                return;
            }

            var items = _nameTagDrawItems;
            items.Clear();
            var tagLayouts = _nameTagLayouts;
            tagLayouts.Clear();
            var briefNameTags = BriefNameTags;
            if (_snapshotFrame == false)
            {
                _nameTagVisibleFrame++;
            }

            if (ShowNameTags && _snapshotHideAvatars == false && directory is { Count: > 0 } tags)
            {
                var permit = NameTagPermit;
                var selfPosition = (Vector3?)null;
                var showDistance = ShowNameTagDistance;
                if (permit is not null || showDistance)
                {
                    foreach (var candidate in _nameTagNear)
                    {
                        if (candidate.Id == selfId)
                        {
                            selfPosition = candidate.Position;
                            break;
                        }
                    }
                }

                foreach (var avatar in _nameTagNear)
                {
                    if (avatar.Shape != WorldPrimitiveShape.Avatar
                        // The official viewer draws your own tag in third person and hides it with the
                        // avatar in first person (llvoavatar.cpp:3580-3588).
                        || (avatar.Id == selfId && _mouselookMode)
                        || (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                        || tags.TryGet(avatar.Id, out var tag) == false
                        || tag.IsEmpty
                        || (permit is not null
                            && avatar.Id != selfId
                            && permit(avatar.Id, selfPosition is { } self ? Vector3.Distance(self, avatar.Position) : float.MaxValue) == false))
                    {
                        continue;
                    }

                    // Use the presented root when the skinned overlay has one, so the tag follows the
                    // dead-reckoned body between simulator updates instead of lagging at the raw sample.
                    var rootPosition = avatar.Position;
                    if (_remoteSkin.State.TryGetRootMatrix(avatar.Id, out var rootMatrix)
                        || _selfSkin.State.TryGetRootMatrix(avatar.Id, out rootMatrix))
                    {
                        rootPosition = rootMatrix.Translation;
                    }

                    // Prefer the measured head attachment height (the furry's mesh head sits far below a
                    // classic human's fixed height); the fixed estimate remains the fallback for avatars
                    // whose only head geometry is a rigged mesh with no rigid head attachment.
                    var headHeight = _nameTagHeadHeights.TryGetValue(avatar.Id, out var measuredHeadHeight)
                        && measuredHeadHeight > 0.1f
                        ? WorldAvatarNameTagLayout.WithHeadClearance(measuredHeadHeight)
                        : _nameTagJointAnchors.TryGetValue(avatar.Id, out var jointAnchor)
                            ? jointAnchor
                            : WorldAvatarNameTagLayout.EstimateHeadHeight(avatar);
                    var headPosition = SecondLifeCoordinates.ToRenderPosition(
                        rootPosition + new Vector3(0, 0, headHeight));
                    // Chat keeps the name text visible to 40 m (LLVOAvatar sets CHAT_NORMAL_RADIUS * 2
                    // while chat is shown); otherwise tags fade from 20 m to 25 m. The apparent-angle
                    // ramp applies on top of the distance fade.
                    WorldAvatarChatBubble? bubble = null;
                    if (ShowChatBubbles
                        && ChatBubbleDirectory is { Count: > 0 } chatDirectory
                        && chatDirectory.TryGet(avatar.Id, out var foundBubble)
                        && foundBubble.Text.Length > 0)
                    {
                        bubble = foundBubble;
                    }

                    var avatarRadius = MathF.Max(0.5f, headHeight * 0.55f);
                    // LLHUDNameTag::updateVisibility pushes the tag toward the camera by the avatar's
                    // radius and measures the fade from there (llhudnametag.cpp:583-603).
                    if (WorldAvatarNameTagLayout.TryPushTowardCamera(headPosition, cameraRender, viewProjection, avatarRadius, out var tagPosition) == false)
                    {
                        continue;
                    }

                    var distance = Vector3.Distance(tagPosition, cameraRender);
                    var alpha = WorldAvatarNameTagLayout.FadeAlpha(distance, bubble is not null)
                        * WorldAvatarNameTagLayout.ApparentAngleAlpha(avatarRadius, Vector3.Distance(headPosition, cameraRender));
                    var projected = WorldAvatarNameTagLayout.TryProjectToScreen(
                        tagPosition,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen,
                        out var windowDepth);
                    // "Show briefly": the timer runs while the avatar is in view (its tag anchor on screen), even
                    // after the tag has faded or while distance hides it. Out of view the timer is swept, so the
                    // tag shows again when the avatar comes back, like mTimeVisible resetting for an invisible
                    // drawable (llvoavatar.cpp:4970-4974).
                    if (briefNameTags == true
                        && projected == true
                        && screen.X >= 0f && screen.X <= pixelWidth
                        && screen.Y >= 0f && screen.Y <= pixelHeight)
                    {
                        var secondsVisible = NameTagSecondsVisible(avatar.Id, tag, now);
                        if (bubble is null)
                        {
                            alpha *= WorldAvatarNameTagLayout.BriefAlpha(secondsVisible);
                        }
                    }

                    // The official tag pass draws through the water for a resident below the water
                    // height while the camera is above water and transparent water is enabled
                    // (NametagOverWater, llhudnametag.cpp:294-308).
                    var renderOverWater = _waterEnabled
                        && _underwater == false
                        && WaterHeight is { } waterHeight
                        && avatar.Position.Z < waterHeight;
                    if (alpha <= 0.01f || projected == false)
                    {
                        continue;
                    }

                    // The "Show briefly" timer above goes by the tag without the distance, or walking would restart it
                    var shownTag = showDistance && avatar.Id != selfId && selfPosition is { } from
                        ? tag.WithDistance(Vector3.Distance(from, avatar.Position))
                        : tag;
                    if (GetOrCreateNameTagTexture(api, avatar.Id, shownTag, pixelScale, now) is not { } texture)
                    {
                        continue;
                    }

                    // Official tags are a fixed pixel size at every distance; only alpha changes
                    // (llhudnametag.cpp:276-312), so the bitmap draws at its native device-pixel size.
                    var height = (float)Math.Max(1, texture.Height);
                    var width = (float)Math.Max(1, texture.Width);
                    var tagLeft = screen.X - width * 0.5f;
                    var tagTop = screen.Y - height - WorldAvatarNameTagLayout.VerticalScreenOffsetPixels;
                    // A tag entirely off screen is hidden unless chat is showing (setVisibleOffScreen),
                    // in which case it is held at the screen edge like projectPosAgentToScreenEdge.
                    if (bubble is null
                        && (tagLeft + width < 0
                            || tagLeft > pixelWidth
                            || tagTop + height < 0
                            || tagTop > pixelHeight))
                    {
                        continue;
                    }

                    NameTagTexture? bubbleTexture = null;
                    var bubbleFade = 1f;
                    if (bubble is not null)
                    {
                        // Nearby-chat bubble lines sit just below the name tag, like LLVOAvatar's chat
                        // lines under the name text. The line fades in three steps over BUBBLE_CHAT_TIME
                        // as the official color ramp does (new -> normal -> old).
                        var age = (TrueTime.UtcNow - bubble.UpdatedAt).TotalSeconds;
                        bubbleFade = age < 8 ? 1f : age < 16 ? 0.78f : 0.55f;
                        var chatColor = new Vector4(0.86f, 0.9f, 1f, 1f);
                        var chatColorKey = (PackColorByte(chatColor.X) << 24)
                            | (PackColorByte(chatColor.Y) << 16)
                            | (PackColorByte(chatColor.Z) << 8)
                            | PackColorByte(chatColor.W);
                        bubbleTexture = GetOrCreateHoverTextTexture(api, bubble.Text, chatColor, chatColorKey, pixelScale, now);
                    }

                    tagLayouts.Add(new NameTagLayout(
                        avatar.Id,
                        texture.Handle,
                        new Vector4(tagLeft, tagTop, width, height),
                        alpha,
                        distance,
                        windowDepth,
                        renderOverWater == false,
                        bubbleTexture?.Handle ?? 0,
                        bubbleTexture is null ? 0 : Math.Max(1, bubbleTexture.Width),
                        bubbleTexture is null ? 0 : Math.Max(1, bubbleTexture.Height),
                        bubbleFade));
                }

                AddSeparatedNameTags(tagLayouts, items, cameraRender, pixelWidth, pixelHeight, now);
            }

            NameTagsDrawn = tagLayouts.Count;
            if (briefNameTags == true)
            {
                SweepNameTagTimers();
            }
            else if (_nameTagVisibleSince.Count > 0)
            {
                _nameTagVisibleSince.Clear();
            }

            if (ShowHoverText)
            {
                CollectHoverTextItems(api, scene, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (voiceDotsLive)
            {
                CollectVoiceDotItems(api, avatars, hiddenAvatars, selfId, cameraPose, cameraRender, viewProjection, pixelWidth, pixelHeight, now, items);
            }
            else if (VoiceDotsDrawn != 0)
            {
                VoiceDotsDrawn = 0;
                VoiceWavesDrawn = 0;
            }

            if (drawInfoLive)
            {
                CollectAvatarDrawInfoItems(api, avatars, hiddenAvatars, selfId, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (_debugBeacons.Count > 0)
            {
                CollectDebugBeaconLabels(api, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (TrackerBeacon is not null)
            {
                CollectTrackerBeaconLabel(api, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (_snapGuideLabels.Count > 0)
            {
                CollectSnapGuideLabels(api, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (iconsLive)
            {
                CollectScriptErrorIcons(api, scene, cameraPose, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
                // The bounce-in and the fades animate without any other change.
                RequestNextFrameRendering();
            }
            else
            {
                _scriptErrorIconRects.Clear();
            }

            DrawNameTagItems(api, framebuffer, pixelWidth, pixelHeight, sceneDepthAvailable, items, now);
        }

        /// <summary>
        /// HUD-only World view: just the llSetText of the agent's own HUD prims, drawn over the HUD like
        /// renderAllHUD; world name tags, hover text and labels need the world camera and are skipped.
        /// </summary>
        private void DrawHudOnlyHoverText(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            var scene = Scene;
            if (scene is null || ShowHoverText == false || HudVisible == false || pixelWidth <= 0 || pixelHeight <= 0)
            {
                return;
            }

            var now = Stopwatch.GetTimestamp();
            if (now < _nameTagRasterRetryAfter)
            {
                return;
            }

            RefreshHoverTextScan(scene, now);
            var items = _nameTagDrawItems;
            items.Clear();
            if (_hoverTextHudIds.Count > 0)
            {
                var pixelScale = Bounds.Width > 0.5 ? pixelWidth / (float)Bounds.Width : 1f;
                AddHudHoverTextItems(api, scene, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            DrawNameTagItems(api, framebuffer, pixelWidth, pixelHeight, sceneDepthAvailable: false, items, now);
        }

        /// <summary>Sorts and draws the collected tag, hover-text and label quads.</summary>
        private void DrawNameTagItems(
            OpenGlApi api,
            int framebuffer,
            int pixelWidth,
            int pixelHeight,
            bool sceneDepthAvailable,
            List<NameTagDrawItem> items,
            long now)
        {
            if (items.Count == 0)
            {
                return;
            }

            // Far tags first so nearer tags overlap them, like the official viewer's back-to-front sort.
            items.Sort(static (left, right) => right.Distance.CompareTo(left.Distance));
            var requiredFloats = items.Count * 6 * 4;
            if (_nameTagVertexData.Length < requiredFloats)
            {
                _nameTagVertexData = new float[Math.Max(requiredFloats, _nameTagVertexData.Length * 2)];
            }

            var vertices = _nameTagVertexData;
            var offset = 0;
            foreach (var item in items)
            {
                var left = item.X;
                var top = item.Y;
                var right = item.X + item.Width;
                var bottom = item.Y + item.Height;
                // The bitmap's first row is its top, and GL treats the first uploaded row as v=0.
                AddVertex(vertices, ref offset, left, top, 0, 0);
                AddVertex(vertices, ref offset, left, bottom, 0, 1);
                AddVertex(vertices, ref offset, right, bottom, 1, 1);
                AddVertex(vertices, ref offset, left, top, 0, 0);
                AddVertex(vertices, ref offset, right, bottom, 1, 1);
                AddVertex(vertices, ref offset, right, top, 1, 0);
            }

            if (EnsureNameTagResources(api) == false)
            {
                return;
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.DepthMask(false);
            SetCullFace(api, false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.One, OpenGlApi.OneMinusSourceAlpha);
            api.UseProgram(_nameTagProgram);
            api.Uniform2f(_nameTagViewportLocation, pixelWidth, pixelHeight);
            api.Uniform1i(_nameTagTextureLocation, 0);
            // Two depth paths, chosen by what the HUD framebuffer carries. With a scene target the
            // scene depth lives in its own texture (the HUD framebuffer has no scene depth
            // attachment), so the fragment shader compares against a sample of it. On Low quality
            // the scene rendered straight to the backbuffer, so its depth buffer is current and
            // the fixed-function test compares the quad's anchor depth directly.
            var depthTest = NameTagDepthTesting;
            var sampleSceneDepth = depthTest && sceneDepthAvailable && _sceneDepthTexture != 0;
            if (sampleSceneDepth)
            {
                api.ActiveTexture(OpenGlApi.Texture0 + 1);
                api.BindTexture(OpenGlApi.Texture2D, _sceneDepthTexture);
                api.Uniform1i(_nameTagSceneDepthLocation, 1);
                api.Disable(OpenGlApi.DepthTest);
            }
            else if (depthTest)
            {
                api.Enable(OpenGlApi.DepthTest);
                api.DepthFunc(OpenGlApi.LessOrEqual);
            }
            else
            {
                api.Disable(OpenGlApi.DepthTest);
            }
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindVertexArray(_nameTagVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _nameTagVertexBuffer);
            var vertexBytes = offset * sizeof(float);
            var verticesHandle = GCHandle.Alloc(vertices, GCHandleType.Pinned);
            try
            {
                api.BufferData(OpenGlApi.ArrayBuffer, new IntPtr(vertexBytes), verticesHandle.AddrOfPinnedObject(), OpenGlApi.DynamicDraw);
            }
            finally
            {
                verticesHandle.Free();
            }
            var firstVertex = 0;
            foreach (var item in items)
            {
                api.BindTexture(OpenGlApi.Texture2D, item.Texture);
                api.Uniform1f(_nameTagAlphaLocation, item.Alpha);
                api.Uniform1f(_nameTagDepthLocation, item.WindowDepth);
                if (sampleSceneDepth)
                {
                    // Over-water tags skip the depth compare; official uses GL_ALWAYS for them.
                    api.Uniform1f(_nameTagDepthTestLocation, item.DepthTest ? 1f : 0f);
                }
                else
                {
                    api.Uniform1f(_nameTagDepthTestLocation, 0f);
                    api.DepthFunc(item.DepthTest ? OpenGlApi.LessOrEqual : OpenGlApi.Always);
                }
                api.DrawArrays(OpenGlApi.Triangles, firstVertex, 6);
                firstVertex += 6;
            }

            // Restore the state the next frame's scene pass expects and drop the material binding
            // cache, which does not know about the textures bound directly above.
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.BindVertexArray(_vertexArray);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            SetCullFace(api, true);
            api.Disable(OpenGlApi.Blend);
            _activeMaterialTextureUnit = -1;
            InvalidateMaterialTextureBindings();
            PruneNameTagTextures(api, now);
        }

        /// <summary>
        /// Applies LLHUDNameTag::updateAll's overlap avoidance (llhudnametag.cpp:731-847) and emits the
        /// tag and chat-bubble quads. While the camera is still (under 0.1 m/s) overlapping tags are
        /// pushed apart and each tag's offset eases toward its target with a 0.2 s time constant; while
        /// it moves the offsets hold. Every tag is kept inside the viewport (updateScreenPos).
        /// </summary>
        private void AddSeparatedNameTags(
            List<NameTagLayout> layouts,
            List<NameTagDrawItem> items,
            Vector3 cameraRender,
            int pixelWidth,
            int pixelHeight,
            long now)
        {
            var deltaSeconds = _nameTagLastLayoutTimestamp == 0
                ? 0f
                : (float)Stopwatch.GetElapsedTime(_nameTagLastLayoutTimestamp, now).TotalSeconds;
            var cameraSpeed = deltaSeconds > 0.0001f
                ? Vector3.Distance(cameraRender, _nameTagLastLayoutCamera) / deltaSeconds
                : 0f;
            _nameTagLastLayoutTimestamp = now;
            _nameTagLastLayoutCamera = cameraRender;
            _nameTagLayoutFrame++;
            var count = layouts.Count;
            if (count == 0)
            {
                return;
            }

            var stable = cameraSpeed <= WorldAvatarNameTagLayout.OverlapMaximumStableCameraVelocity;
            // Far to near, the official sVisibleTextObjects order the overlap pass walks.
            layouts.Sort(static (left, right) => right.Distance.CompareTo(left.Distance));
            if (_nameTagRectScratch.Length < count)
            {
                _nameTagRectScratch = new Vector4[Math.Max(count, _nameTagRectScratch.Length * 2)];
                _nameTagTargetScratch = new Vector2[_nameTagRectScratch.Length];
            }

            var rects = _nameTagRectScratch.AsSpan(0, count);
            var targets = _nameTagTargetScratch.AsSpan(0, count);
            for (var index = 0; index < count; index++)
            {
                rects[index] = layouts[index].Rect;
                targets[index] = WorldAvatarNameTagLayout.ClampOffset(rects[index], Vector2.Zero, pixelWidth, pixelHeight);
            }

            if (stable && count > 1)
            {
                WorldAvatarNameTagLayout.ResolveOverlapTargets(rects, targets, pixelWidth, pixelHeight);
            }

            var interpolant = WorldAvatarNameTagLayout.DampingInterpolant(deltaSeconds);
            for (var index = 0; index < count; index++)
            {
                var layout = layouts[index];
                var previous = _nameTagOffsets.TryGetValue(layout.AvatarId, out var stored) ? stored.Offset : Vector2.Zero;
                var offset = stable ? Vector2.Lerp(previous, targets[index], interpolant) : previous;
                _nameTagOffsets[layout.AvatarId] = (offset, _nameTagLayoutFrame);
                var drawn = WorldAvatarNameTagLayout.ClampOffset(layout.Rect, offset, pixelWidth, pixelHeight);
                var left = layout.Rect.X + drawn.X;
                var top = layout.Rect.Y + drawn.Y;
                items.Add(new NameTagDrawItem(
                    layout.AvatarId,
                    layout.Texture,
                    left,
                    top,
                    layout.Rect.Z,
                    layout.Rect.W,
                    layout.Alpha,
                    layout.Distance,
                    layout.WindowDepth,
                    layout.DepthTest));
                if (layout.BubbleTexture != 0)
                {
                    items.Add(new NameTagDrawItem(
                        layout.AvatarId,
                        layout.BubbleTexture,
                        left + ((layout.Rect.Z - layout.BubbleWidth) * 0.5f),
                        top + layout.Rect.W + 2f,
                        layout.BubbleWidth,
                        layout.BubbleHeight,
                        layout.Alpha * layout.BubbleFade,
                        layout.Distance + 0.001f,
                        layout.WindowDepth,
                        layout.DepthTest));
                }
            }

            if (_nameTagOffsets.Count > count + 32)
            {
                _nameTagStaleOffsets.Clear();
                foreach (var pair in _nameTagOffsets)
                {
                    if (pair.Value.Frame != _nameTagLayoutFrame)
                    {
                        _nameTagStaleOffsets.Add(pair.Key);
                    }
                }

                foreach (var avatarId in _nameTagStaleOffsets)
                {
                    _nameTagOffsets.Remove(avatarId);
                }
            }
        }

        private static void AddVertex(float[] vertices, ref int offset, float x, float y, float u, float v)
        {
            vertices[offset] = x;
            vertices[offset + 1] = y;
            vertices[offset + 2] = u;
            vertices[offset + 3] = v;
            offset += 4;
        }

        private NameTagTexture? GetOrCreateNameTagTexture(
            OpenGlApi api,
            Guid avatarId,
            WorldAvatarNameTag tag,
            double pixelScale,
            long now)
        {
            if (_nameTagTextures.TryGetValue(avatarId, out var cached)
                && cached.PrimaryLine == tag.PrimaryLine
                && cached.SecondaryLine == tag.SecondaryLine
                && cached.StatusLine == tag.StatusLine
                && cached.TitleLine == tag.TitleLine
                && cached.NameRgb == tag.NameRgb
                && Math.Abs(cached.PixelScale - pixelScale) < 0.01)
            {
                cached.LastUsed = now;
                return cached;
            }

            WorldNameTagTextureData? data;
            try
            {
                data = WorldNameTagTextureFactory.Create(tag.PrimaryLine, tag.SecondaryLine, tag.StatusLine, tag.TitleLine, pixelScale, tag.NameRgb);
            }
            catch (Exception exception)
            {
                // The drawing backend may not be ready on a context-lost frame; retry soon but do
                // not rasterize (and log) for every visible avatar on every frame in the meantime.
                _nameTagRasterRetryAfter = now + Stopwatch.Frequency * 5;
                Trace.TraceWarning($"Could not rasterize name tag for {avatarId}: {exception.Message}");
                return null;
            }

            if (data is null)
            {
                return null;
            }

            if (cached is not null)
            {
                var previousHandle = cached.Handle;
                if (previousHandle != 0)
                {
                    api.DeleteTextures(1, ref previousHandle);
                }
            }

            var texture = CreateTextTexture(api, data.Width, data.Height, data.Rgba, tag.PrimaryLine, tag.SecondaryLine, tag.StatusLine, tag.TitleLine, tag.NameRgb, pixelScale, now);
            _nameTagTextures[avatarId] = texture;
            return texture;
        }

        private static NameTagTexture CreateTextTexture(
            OpenGlApi api,
            int width,
            int height,
            byte[] rgba,
            string primaryLine,
            string secondaryLine,
            string statusLine,
            string titleLine,
            uint? nameRgb,
            double pixelScale,
            long now)
        {
            api.ActiveTexture(OpenGlApi.Texture0);
            api.GenTextures(1, out var handle);
            api.BindTexture(OpenGlApi.Texture2D, handle);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
            var pixels = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    width,
                    height,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    pixels.AddrOfPinnedObject());
            }
            finally
            {
                pixels.Free();
            }

            return new NameTagTexture
            {
                Handle = handle,
                Width = width,
                Height = height,
                PrimaryLine = primaryLine,
                SecondaryLine = secondaryLine,
                StatusLine = statusLine,
                TitleLine = titleLine,
                NameRgb = nameRgb,
                PixelScale = pixelScale,
                LastUsed = now,
            };
        }

        /// <summary>
        /// Collects the llSetText quads. The anchor and fade follow the official viewer: the object's
        /// render position (linked children and worn objects resolved through the scene's transform
        /// chain) + scale.z * 0.6 (LLViewerObject::updateText), pushed toward the camera by the object's
        /// radius (LLHUDText::updateVisibility) before the chosen fade distance (LLHUDText: 8 m) with a 4 m range.
        /// Text on the agent's HUD attachments is drawn over the HUD at its HUD-space anchor, unoccluded and
        /// unfaded (<see cref="AddHudHoverTextItems"/>), and text worn by a muted resident is hidden.
        /// The id set is rescanned at most once per second (and immediately on a region generation
        /// change); each frame resolves current objects by id, because a busy region's revision changes
        /// almost every frame and a full Capture() each time allocated hundreds of kilobytes per frame.
        /// </summary>
        private void CollectHoverTextItems(
            OpenGlApi api,
            WorldScene scene,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            RefreshHoverTextScan(scene, now);

            var hiddenAvatars = HiddenAvatars;
            var hoverTextFilter = HoverTextFilter;
            var textDistance = (float)FloatingTextDistance;
            var worldTextCount = textDistance > 0 ? _hoverTextObjectIds.Count : 0;
            var resting = 0;
            for (var index = 0; index < worldTextCount; index++)
            {
                if (HoverTextRestEnabled && _hoverTextRests[index].Holds(cameraRender, textDistance, now))
                {
                    resting++;
                    continue;
                }

                var objectId = _hoverTextObjectIds[index];
                var wearerId = _hoverTextWearerIds[index];
                if (scene.TryGetObject(objectId, out var worldObject) == false || worldObject is null)
                {
                    continue;
                }

                var text = worldObject.HoverText;
                if (string.IsNullOrEmpty(text)
                    || (wearerId != Guid.Empty && hiddenAvatars is not null && hiddenAvatars.Contains(wearerId))
                    || (hoverTextFilter is not null && hoverTextFilter.Allows(objectId, false) == false))
                {
                    continue;
                }

                if (hoverTextFilter is not null)
                {
                    text = hoverTextFilter.TransformText(text);
                }

                // getRenderPosition(): worn objects follow their bone, linked children their parent chain.
                Vector3 renderPosition;
                if (wearerId != Guid.Empty)
                {
                    if (scene.TryGetAvatarAttachmentTransform(objectId, out var attachmentTransform))
                    {
                        renderPosition = attachmentTransform.Translation;
                    }
                    else if (scene.TryGetObject(wearerId, out var wearer) && wearer is not null)
                    {
                        renderPosition = wearer.Position;
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    renderPosition = scene.TryGetRigidRenderTransform(objectId, out var rigidTransform)
                        ? rigidTransform.Translation
                        : worldObject.Position;
                }

                var anchor = SecondLifeCoordinates.ToRenderPosition(
                    renderPosition + new Vector3(0, 0, worldObject.Scale.Z * 0.6f));
                // The drawable radius is half the bounding box diagonal.
                var radius = worldObject.Scale.Length() * 0.5f;
                // The text is pushed towards the camera by the radius; seen from as near as twice that, up to the camera
                var beyond = Vector3.Distance(anchor, cameraRender) - (2f * radius) - textDistance - FloatingTextFadeRange;
                if (beyond > 0f)
                {
                    _hoverTextRests[index] = new HoverTextRest(cameraRender, textDistance, beyond, now);
                    continue;
                }

                if (WorldAvatarNameTagLayout.TryPushTowardCamera(anchor, cameraRender, viewProjection, radius, out var textPosition) == false)
                {
                    continue;
                }

                var distance = Vector3.Distance(textPosition, cameraRender);
                var alpha = Math.Clamp(1f - ((distance - textDistance) / FloatingTextFadeRange), 0f, 1f);
                if (alpha <= 0.01f
                    || WorldAvatarNameTagLayout.TryProjectToScreen(
                        textPosition,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen,
                        out var windowDepth) == false)
                {
                    continue;
                }

                var color = worldObject.HoverTextColor;
                var colorKey = (PackColorByte(color.X) << 24)
                    | (PackColorByte(color.Y) << 16)
                    | (PackColorByte(color.Z) << 8)
                    | PackColorByte(color.W);
                if (GetOrCreateHoverTextTexture(api, text, color, colorKey, pixelScale, now) is not { } texture)
                {
                    continue;
                }

                // LLHUDText draws at a fixed font size; keep the bitmap's native device-pixel size.
                var height = (float)Math.Max(1, texture.Height);
                var width = height * texture.Width / Math.Max(1, texture.Height);
                if (screen.X + width * 0.5f < 0
                    || screen.X - width * 0.5f > pixelWidth
                    || screen.Y - height > pixelHeight)
                {
                    continue;
                }

                items.Add(new NameTagDrawItem(
                    worldObject.Id,
                    texture.Handle,
                    screen.X - width * 0.5f,
                    screen.Y - height - 2f,
                    width,
                    height,
                    alpha,
                    distance,
                    windowDepth,
                    true));
            }

            HoverTextsResting = resting;
            if (_hoverTextHudIds.Count > 0 && HudVisible)
            {
                AddHudHoverTextItems(api, scene, pixelWidth, pixelHeight, pixelScale, now, items);
            }
        }

        /// <summary>Diagnostics: floating texts known in the world, and those passed over in the last frame as too far away.</summary>
        internal int HoverTextsKnown => _hoverTextObjectIds.Count;

        internal int HoverTextsResting { get; private set; }

        /// <summary>Whether texts too far away are passed over; off for a comparison.</summary>
        internal bool HoverTextRestEnabled { get; set; } = true;

        /// <summary>
        /// Rescans which objects carry hover text (at most once a second, or on a new scene generation), split
        /// into world/worn objects and the agent's own HUD prims. The HUD-only view uses just the HUD list.
        /// </summary>
        private void RefreshHoverTextScan(WorldScene scene, long now)
        {
            var version = scene.CaptureVersion();
            var generationChanged = version.Generation != _hoverTextGeneration;
            var scanDue = _hoverTextScanTimestamp == 0
                || generationChanged
                || (version.Revision != _hoverTextRevision
                    && Stopwatch.GetElapsedTime(_hoverTextScanTimestamp, now).TotalSeconds >= 1.0);
            if (scanDue)
            {
                _hoverTextRevision = version.Revision;
                _hoverTextGeneration = version.Generation;
                _hoverTextScanTimestamp = now;
                _hoverTextObjectIds.Clear();
                _hoverTextWearerIds.Clear();
                _hoverTextRests.Clear();
                _hoverTextHudIds.Clear();
                // Only hover-text objects and their parent chains: a full scene snapshot here cost ~11 ms a
                // second in a 15k-object region.
                var withText = _hoverTextCandidates;
                var byLocalId = _hoverTextObjectsByLocalId;
                scene.CollectHoverTextObjects(withText, byLocalId);
                foreach (var worldObject in withText)
                {
                    if (WorldAttachmentHierarchy.IsHudAttachment(worldObject, byLocalId))
                    {
                        if (WorldAttachmentHierarchy.TryFindAttachmentRoot(worldObject, byLocalId, out var hudRoot)
                            && WorldHudLayout.IsHudPoint(hudRoot.AttachmentPoint))
                        {
                            _hoverTextHudIds.Add((worldObject.Id, hudRoot.AttachmentPoint));
                        }

                        continue;
                    }

                    _hoverTextObjectIds.Add(worldObject.Id);
                    _hoverTextWearerIds.Add(FindWearer(worldObject, byLocalId));
                    _hoverTextRests.Add(default);
                }

                withText.Clear();
                byLocalId.Clear();
            }
        }

        /// <summary>
        /// llSetText on the agent's own HUD attachments. LLViewerObject::updateText anchors it at the HUD-space
        /// render position + scale.z * 0.6 (llviewerobject.cpp:6351-6356); LLHUDText::updateVisibility keeps HUD
        /// text always visible (llhudtext.cpp:353-359) and renderAllHUD draws it after the HUD with the depth test
        /// off (llhudtext.cpp:571-584), one text pixel per screen pixel (llhudrender.cpp:76-80). The anchor maps
        /// through the same orthographic HUD camera as <see cref="DrawHud"/>: HUD +y is screen left, +z up, one
        /// unit is the viewport height, and only the attachment point is spread by the aspect. The local offset
        /// is resolved each frame from the object's short parent chain, so scripted HUD moves do not wait for
        /// the once-a-second rescan.
        /// </summary>
        private void AddHudHoverTextItems(
            OpenGlApi api,
            WorldScene scene,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            var aspect = pixelWidth / (float)Math.Max(1, pixelHeight);
            var hoverTextFilter = HoverTextFilter;
            foreach (var (objectId, point) in _hoverTextHudIds)
            {
                if (scene.TryGetObject(objectId, out var worldObject) == false
                    || worldObject is null
                    || string.IsNullOrEmpty(worldObject.HoverText)
                    || (hoverTextFilter is not null && hoverTextFilter.Allows(objectId, true) == false)
                    || TryResolveAvatarLocalPosition(scene, worldObject, out var local, out var root) == false)
                {
                    continue;
                }

                var place = WorldHudPlacement.PlaceOf(point, root, aspect);
                var size = _hudPlacement?.Size ?? 1f;
                place = _hudPlacement?.Place(point, place) ?? place;
                // The HUD zoom scales HUD positions about the screen centre (get_hud_matrices).
                var hudScale = pixelHeight * _hudCurrentZoom;
                var screenX = pixelWidth * 0.5f + (place.X - (local.Y - root.Y) * size) * hudScale;
                var screenY = pixelHeight * 0.5f - (place.Y + (local.Z - root.Z + worldObject.Scale.Z * 0.6f) * size) * hudScale;
                var color = worldObject.HoverTextColor;
                var colorKey = (PackColorByte(color.X) << 24)
                    | (PackColorByte(color.Y) << 16)
                    | (PackColorByte(color.Z) << 8)
                    | PackColorByte(color.W);
                var hudText = hoverTextFilter is null ? worldObject.HoverText : hoverTextFilter.TransformText(worldObject.HoverText);
                if (GetOrCreateHoverTextTexture(api, hudText, color, colorKey, pixelScale, now) is not { } texture)
                {
                    continue;
                }

                var height = (float)Math.Max(1, texture.Height);
                var width = height * texture.Width / Math.Max(1, texture.Height);
                if (screenX + width * 0.5f < 0
                    || screenX - width * 0.5f > pixelWidth
                    || screenY < 0
                    || screenY - height > pixelHeight)
                {
                    continue;
                }

                // Distance -1 sorts HUD text after all world text (drawn last, on top); no depth test.
                items.Add(new NameTagDrawItem(
                    worldObject.Id,
                    texture.Handle,
                    screenX - width * 0.5f,
                    screenY - height,
                    width,
                    height,
                    1f,
                    -1f,
                    0f,
                    false));
            }
        }

        /// <summary>
        /// The object's position relative to its avatar: the rigid parent chain (rotation then translation per
        /// link) composed up to, not including, the avatar. HUD attachment chains are one or two links long.
        /// </summary>
        private static bool TryResolveAvatarLocalPosition(WorldScene scene, WorldSceneObject worldObject, out Vector3 position, out Vector3 rootPosition)
        {
            position = worldObject.Position;
            rootPosition = position;
            var current = worldObject;
            for (var depth = 0; depth < 64; depth++)
            {
                if (current.ParentLocalId == 0
                    || scene.TryGetObjectByLocalId(current.ParentLocalId, out var parent) == false
                    || parent is null)
                {
                    return false;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return true;
                }

                position = Vector3.Transform(position, parent.Rotation) + parent.Position;
                rootPosition = parent.Position;
                current = parent;
            }

            return false;
        }

        /// <summary>The avatar wearing <paramref name="worldObject"/>'s linkset, or <see cref="Guid.Empty"/>.</summary>
        private static Guid FindWearer(WorldSceneObject worldObject, IReadOnlyDictionary<uint, WorldSceneObject> byLocalId)
        {
            var current = worldObject;
            var worn = false;
            for (var depth = 0; depth < 64; depth++)
            {
                worn |= current.AttachmentPoint != 0;
                if (current.ParentLocalId == 0 || byLocalId.TryGetValue(current.ParentLocalId, out var parent) == false)
                {
                    return Guid.Empty;
                }

                if (parent.Shape == WorldPrimitiveShape.Avatar)
                {
                    return worn ? parent.Id : Guid.Empty;
                }

                current = parent;
            }

            return Guid.Empty;
        }

        private static uint PackColorByte(float value)
        {
            return (uint)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }

        private NameTagTexture? GetOrCreateHoverTextTexture(
            OpenGlApi api,
            string text,
            Vector4 color,
            uint colorKey,
            double pixelScale,
            long now)
        {
            var key = (text, colorKey);
            if (_hoverTextTextures.TryGetValue(key, out var cached)
                && Math.Abs(cached.PixelScale - pixelScale) < 0.01)
            {
                cached.LastUsed = now;
                return cached;
            }

            WorldHoverTextTextureData? data;
            try
            {
                data = WorldHoverTextTextureFactory.Create(text, color, pixelScale);
            }
            catch (Exception exception)
            {
                // Retry soon without rasterizing (and logging) for every object on every frame.
                _nameTagRasterRetryAfter = now + Stopwatch.Frequency * 5;
                Trace.TraceWarning($"Could not rasterize hover text: {exception.Message}");
                return null;
            }

            if (data is null)
            {
                return null;
            }

            if (cached is not null && cached.Handle != 0)
            {
                var previousHandle = cached.Handle;
                api.DeleteTextures(1, ref previousHandle);
            }

            var texture = CreateTextTexture(api, data.Width, data.Height, data.Rgba, text, string.Empty, string.Empty, string.Empty, null, pixelScale, now);
            _hoverTextTextures[key] = texture;
            return texture;
        }

        /// <summary>Compiles the tag program and creates its VAO on first use after context creation.</summary>
        private bool EnsureNameTagResources(OpenGlApi api)
        {
            if (_nameTagProgram != 0)
            {
                return true;
            }

            if (_nameTagShaderFailed)
            {
                return false;
            }

            var errors = new List<string>();
            foreach (var sources in GetNameTagShaderSources(GlProfileType.OpenGL))
            {
                try
                {
                    _nameTagProgram = CreateLinkedProgram(api, sources.VertexShader, sources.FragmentShader);
                    break;
                }
                catch (NotSupportedException exception)
                {
                    errors.Add($"{sources.Name}: {exception.Message}");
                }
            }

            if (_nameTagProgram == 0)
            {
                _nameTagShaderFailed = true;
                Trace.TraceWarning($"Name-tag shaders unavailable: {string.Join(" | ", errors)}");
                return false;
            }

            _nameTagViewportLocation = api.GetUniformLocation(_nameTagProgram, "uViewportSize");
            _nameTagTextureLocation = api.GetUniformLocation(_nameTagProgram, "uTagTexture");
            _nameTagAlphaLocation = api.GetUniformLocation(_nameTagProgram, "uAlpha");
            _nameTagDepthLocation = api.GetUniformLocation(_nameTagProgram, "uTagDepth");
            _nameTagDepthTestLocation = api.GetUniformLocation(_nameTagProgram, "uDepthTest");
            _nameTagSceneDepthLocation = api.GetUniformLocation(_nameTagProgram, "uSceneDepth");
            api.GenVertexArrays(1, out _nameTagVertexArray);
            api.GenBuffers(1, out _nameTagVertexBuffer);
            api.BindVertexArray(_nameTagVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _nameTagVertexBuffer);
            const int stride = 4 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 2, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(2 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
            return true;
        }

        /// <summary>Releases textures for avatars that have not been drawn for a minute.</summary>
        private void PruneNameTagTextures(OpenGlApi api, long now)
        {
            if (now - _nameTagLastPruneTimestamp < Stopwatch.Frequency * 30)
            {
                return;
            }

            _nameTagLastPruneTimestamp = now;
            List<Guid>? stale = null;
            foreach (var pair in _nameTagTextures)
            {
                if (now - pair.Value.LastUsed > Stopwatch.Frequency * 60)
                {
                    (stale ??= []).Add(pair.Key);
                }
            }

            if (stale is not null)
            {
                foreach (var avatarId in stale)
                {
                    if (_nameTagTextures.Remove(avatarId, out var texture) && texture.Handle != 0)
                    {
                        var handle = texture.Handle;
                        api.DeleteTextures(1, ref handle);
                    }
                }
            }

            List<(string Text, uint Color)>? staleHover = null;
            foreach (var pair in _hoverTextTextures)
            {
                if (now - pair.Value.LastUsed > Stopwatch.Frequency * 60)
                {
                    (staleHover ??= []).Add(pair.Key);
                }
            }

            if (staleHover is not null)
            {
                foreach (var key in staleHover)
                {
                    if (_hoverTextTextures.Remove(key, out var texture) && texture.Handle != 0)
                    {
                        var handle = texture.Handle;
                        api.DeleteTextures(1, ref handle);
                    }
                }
            }
        }

        /// <summary>Deletes the tag program, buffers and textures with the other GL resources on context teardown.</summary>
        private void DeleteNameTagResources(OpenGlApi api)
        {
            foreach (var texture in _nameTagTextures.Values)
            {
                if (texture.Handle != 0)
                {
                    var handle = texture.Handle;
                    api.DeleteTextures(1, ref handle);
                }
            }

            _nameTagTextures.Clear();
            foreach (var texture in _hoverTextTextures.Values)
            {
                if (texture.Handle != 0)
                {
                    var handle = texture.Handle;
                    api.DeleteTextures(1, ref handle);
                }
            }

            _hoverTextTextures.Clear();
            DeleteScriptErrorIconResources(api);
            DeleteVoiceDotResources(api);
            if (_nameTagVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _nameTagVertexBuffer);
            }

            if (_nameTagVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _nameTagVertexArray);
            }

            if (_nameTagProgram != 0)
            {
                api.DeleteProgram(_nameTagProgram);
                _nameTagProgram = 0;
            }

            ResetNameTagHandles();
        }

        /// <summary>Forgets handles after the context is lost, without issuing GL calls.</summary>
        private void ResetNameTagHandles()
        {
            _nameTagProgram = 0;
            _nameTagViewportLocation = -1;
            _nameTagTextureLocation = -1;
            _nameTagAlphaLocation = -1;
            _nameTagDepthLocation = -1;
            _nameTagDepthTestLocation = -1;
            _nameTagSceneDepthLocation = -1;
            _nameTagVertexArray = 0;
            _nameTagVertexBuffer = 0;
            _nameTagShaderFailed = false;
            _nameTagLastPruneTimestamp = 0;
            _nameTagRasterRetryAfter = 0;
            _nameTagTextures.Clear();
            _nameTagAvatars.Clear();
            _nameTagForest.Clear();
            _nameTagForestCapturedAt = 0;
            _nameTagDrawItems.Clear();
            _nameTagRigidSlots.Clear();
            _nameTagHeadSlots.Clear();
            _nameTagNear.Clear();
            _nameTagNearIds.Clear();
            _nameTagHeadHeights.Clear();
            _nameTagRigidSlotLayout = null;
            _hoverTextTextures.Clear();
            _hoverTextObjectIds.Clear();
            _hoverTextWearerIds.Clear();
            _hoverTextRests.Clear();
            _hoverTextObjectsByLocalId.Clear();
            _nameTagLayouts.Clear();
            _nameTagOffsets.Clear();
            _nameTagLastLayoutTimestamp = 0;
            _hoverTextRevision = -1;
            _hoverTextGeneration = -1;
            _hoverTextScanTimestamp = 0;
            ResetScriptErrorIconHandles();
            ResetVoiceDotHandles();
        }
    }
}

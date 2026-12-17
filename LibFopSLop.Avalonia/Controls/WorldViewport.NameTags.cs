using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>Draw the floating display-name/username tags above other residents.</summary>
        public static readonly StyledProperty<bool> ShowNameTagsProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowNameTags), true);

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
        // Avatars plus their worn linksets, used only to find head attachments. Walking every worn prim under
        // the scene lock each frame cost about 1.4 ms (Debug) with 17 avatars, so the forest is re-captured
        // at most every NameTagForestRefreshSeconds or when the skin layout changes; head heights are
        // still resolved per frame from the current palette.
        private readonly List<WorldSceneObject> _nameTagForest = [];
        private long _nameTagForestCapturedAt;
        private const double NameTagForestRefreshSeconds = 0.1;
        private readonly List<NameTagDrawItem> _nameTagDrawItems = [];
        private readonly Dictionary<Guid, int> _nameTagRigidSlots = [];
        private readonly Dictionary<Guid, float> _nameTagHeadHeights = [];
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

        private sealed class NameTagTexture
        {
            public uint Handle { get; init; }

            public int Width { get; init; }

            public int Height { get; init; }

            public string PrimaryLine { get; init; } = string.Empty;

            public string SecondaryLine { get; init; } = string.Empty;

            public string StatusLine { get; init; } = string.Empty;

            public string TitleLine { get; init; } = string.Empty;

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
                shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
                shaderSources.Add(("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment));
                return shaderSources;
            }

            shaderSources.Add(("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision mediump float;\n" + ModernFragment));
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
            if (((ShowNameTags == false && ShowHoverText == false) && _debugBeacons.Count == 0)
                || pixelWidth <= 0
                || pixelHeight <= 0)
            {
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

            var cameraRender = SecondLifeCoordinates.ToRenderPosition(camera.CapturePose().Eye);
            var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
            // Fresh avatar records every frame (the self tag uses the raw position); the attachment forest
            // is refreshed on a short cadence or when the skin layout changes.
            var avatars = _nameTagAvatars;
            scene.CaptureAvatarRoots(avatars);
            var forestNow = Stopwatch.GetTimestamp();
            var layoutChanged = ReferenceEquals(_remoteSkin.State.Layout, _nameTagRigidSlotLayout) == false;
            if (layoutChanged
                || _nameTagForestCapturedAt == 0
                || Stopwatch.GetElapsedTime(_nameTagForestCapturedAt, forestNow).TotalSeconds >= NameTagForestRefreshSeconds)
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

            WorldAvatarNameTagAnchorResolver.ResolveHeadHeights(
                _nameTagForest,
                _remoteSkin.State,
                _nameTagRigidSlots,
                _nameTagHeadHeights);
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
            if (ShowNameTags && directory is { Count: > 0 } tags)
            {
                foreach (var avatar in avatars)
                {
                    if (avatar.Shape != WorldPrimitiveShape.Avatar
                        // The official viewer draws your own tag in third person and hides it with the
                        // avatar in first person (llvoavatar.cpp:3580-3588).
                        || (avatar.Id == selfId && _mouselookMode)
                        || (hiddenAvatars is not null && hiddenAvatars.Contains(avatar.Id))
                        || tags.TryGet(avatar.Id, out var tag) == false
                        || tag.IsEmpty)
                    {
                        continue;
                    }

                    // Use the presented root when the skinned overlay has one, so the tag follows the
                    // dead-reckoned body between simulator updates instead of lagging at the raw sample.
                    var rootPosition = avatar.Position;
                    if (_remoteSkin.State.TryGetRootMatrix(avatar.Id, out var rootMatrix))
                    {
                        rootPosition = rootMatrix.Translation;
                    }

                    // Prefer the measured head attachment height (the furry's mesh head sits far below a
                    // classic human's fixed height); the fixed estimate remains the fallback for avatars
                    // whose only head geometry is a rigged mesh with no rigid head attachment.
                    var headHeight = _nameTagHeadHeights.TryGetValue(avatar.Id, out var measuredHeadHeight)
                        && measuredHeadHeight > 0.1f
                        ? WorldAvatarNameTagLayout.WithHeadClearance(measuredHeadHeight)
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
                    // The official tag pass draws through the water for a resident below the water
                    // height while the camera is above water and transparent water is enabled
                    // (NametagOverWater, llhudnametag.cpp:294-308).
                    var renderOverWater = _waterEnabled
                        && _underwater == false
                        && WaterHeight is { } waterHeight
                        && avatar.Position.Z < waterHeight;
                    if (alpha <= 0.01f
                        || WorldAvatarNameTagLayout.TryProjectToScreen(
                            tagPosition,
                            viewProjection,
                            pixelWidth,
                            pixelHeight,
                            out var screen,
                            out var windowDepth) == false)
                    {
                        continue;
                    }

                    if (GetOrCreateNameTagTexture(api, avatar.Id, tag, pixelScale, now) is not { } texture)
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
                        var age = (DateTimeOffset.UtcNow - bubble.UpdatedAt).TotalSeconds;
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

            if (ShowHoverText)
            {
                CollectHoverTextItems(api, scene, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

            if (_debugBeacons.Count > 0)
            {
                CollectDebugBeaconLabels(api, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
            }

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
                && Math.Abs(cached.PixelScale - pixelScale) < 0.01)
            {
                cached.LastUsed = now;
                return cached;
            }

            WorldNameTagTextureData? data;
            try
            {
                data = WorldNameTagTextureFactory.Create(tag.PrimaryLine, tag.SecondaryLine, tag.StatusLine, tag.TitleLine, pixelScale);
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

            var texture = CreateTextTexture(api, data.Width, data.Height, data.Rgba, tag.PrimaryLine, tag.SecondaryLine, tag.StatusLine, tag.TitleLine, pixelScale, now);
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
                PixelScale = pixelScale,
                LastUsed = now,
            };
        }

        /// <summary>
        /// Collects the llSetText quads. The anchor and fade follow the official viewer: the object's
        /// render position (linked children and worn objects resolved through the scene's transform
        /// chain) + scale.z * 0.6 (LLViewerObject::updateText), pushed toward the camera by the object's
        /// radius (LLHUDText::updateVisibility) before LLHUDText's 8 m fade distance with a 4 m range.
        /// HUD attachments draw in the HUD pass instead, and text worn by a muted resident is hidden.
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
                var snapshot = scene.Capture(includeAttachmentState: false);
                var hasHoverText = false;
                foreach (var worldObject in snapshot.Objects)
                {
                    if (worldObject.HoverText is { Length: > 0 } && worldObject.Shape != WorldPrimitiveShape.Avatar)
                    {
                        hasHoverText = true;
                        break;
                    }
                }

                if (hasHoverText)
                {
                    var byLocalId = _hoverTextObjectsByLocalId;
                    byLocalId.Clear();
                    foreach (var worldObject in snapshot.Objects)
                    {
                        byLocalId[worldObject.LocalId] = worldObject;
                    }

                    foreach (var worldObject in snapshot.Objects)
                    {
                        if (worldObject.HoverText is not { Length: > 0 }
                            || worldObject.Shape == WorldPrimitiveShape.Avatar
                            || WorldAttachmentHierarchy.IsHudAttachment(worldObject, byLocalId))
                        {
                            continue;
                        }

                        _hoverTextObjectIds.Add(worldObject.Id);
                        _hoverTextWearerIds.Add(FindWearer(worldObject, byLocalId));
                    }

                    byLocalId.Clear();
                }
            }

            var hiddenAvatars = HiddenAvatars;
            for (var index = 0; index < _hoverTextObjectIds.Count; index++)
            {
                var objectId = _hoverTextObjectIds[index];
                var wearerId = _hoverTextWearerIds[index];
                if (scene.TryGetObject(objectId, out var worldObject) == false || worldObject is null)
                {
                    continue;
                }

                var text = worldObject.HoverText;
                if (string.IsNullOrEmpty(text)
                    || (wearerId != Guid.Empty && hiddenAvatars is not null && hiddenAvatars.Contains(wearerId)))
                {
                    continue;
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
                if (WorldAvatarNameTagLayout.TryPushTowardCamera(anchor, cameraRender, viewProjection, radius, out var textPosition) == false)
                {
                    continue;
                }

                var distance = Vector3.Distance(textPosition, cameraRender);
                var alpha = Math.Clamp(1f - ((distance - 8f) / 4f), 0f, 1f);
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

            var texture = CreateTextTexture(api, data.Width, data.Height, data.Rgba, text, string.Empty, string.Empty, string.Empty, pixelScale, now);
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
            _nameTagHeadHeights.Clear();
            _nameTagRigidSlotLayout = null;
            _hoverTextTextures.Clear();
            _hoverTextObjectIds.Clear();
            _hoverTextWearerIds.Clear();
            _hoverTextObjectsByLocalId.Clear();
            _nameTagLayouts.Clear();
            _nameTagOffsets.Clear();
            _nameTagLastLayoutTimestamp = 0;
            _hoverTextRevision = -1;
            _hoverTextGeneration = -1;
            _hoverTextScanTimestamp = 0;
        }
    }
}

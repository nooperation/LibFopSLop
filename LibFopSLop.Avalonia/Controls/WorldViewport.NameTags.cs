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
        private uint _nameTagVertexArray;
        private uint _nameTagVertexBuffer;
        private bool _nameTagShaderFailed;
        private long _nameTagLastPruneTimestamp;
        private long _nameTagRasterRetryAfter;
        private float[] _nameTagVertexData = [];
        private readonly Dictionary<Guid, NameTagTexture> _nameTagTextures = [];
        private readonly List<WorldSceneObject> _nameTagAvatars = [];
        private readonly List<NameTagDrawItem> _nameTagDrawItems = [];
        private readonly Dictionary<Guid, int> _nameTagRigidSlots = [];
        private readonly Dictionary<Guid, float> _nameTagHeadHeights = [];
        private WorldSkinLayout? _nameTagRigidSlotLayout;
        // llSetText hover text shares the tag program, VAO and draw list. The object list is rebuilt
        // only when the scene revision/generation changes; the textures are keyed by text + color.
        private readonly Dictionary<(string Text, uint Color), NameTagTexture> _hoverTextTextures = [];
        private readonly List<WorldSceneObject> _hoverTextObjects = [];
        private long _hoverTextRevision = -1;
        private long _hoverTextGeneration = -1;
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
            Guid AvatarId,
            uint Texture,
            float X,
            float Y,
            float Width,
            float Height,
            float Alpha,
            float Distance);

        /// <summary>GLSL for the screen-space name-tag pass, with the same dialect fallbacks as the sky pass.</summary>
        internal static IReadOnlyList<(string Name, string VertexShader, string FragmentShader)> GetNameTagShaderSources(
            GlProfileType profileType)
        {
            const string ModernVertex = """
                in vec2 aPosition;
                in vec2 aTextureCoordinate;
                uniform vec2 uViewportSize;
                out vec2 vTextureCoordinate;
                void main()
                {
                    vec2 normalized = vec2(
                        aPosition.x / uViewportSize.x * 2.0 - 1.0,
                        1.0 - aPosition.y / uViewportSize.y * 2.0);
                    gl_Position = vec4(normalized, 0.0, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                }
                """;
            const string ModernFragment = """
                uniform sampler2D uTagTexture;
                uniform float uAlpha;
                in vec2 vTextureCoordinate;
                out vec4 outputColor;
                void main()
                {
                    // The bitmap is premultiplied alpha; scaling the whole vector fades it correctly.
                    outputColor = texture(uTagTexture, vTextureCoordinate) * uAlpha;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec2 aPosition;
                attribute vec2 aTextureCoordinate;
                uniform vec2 uViewportSize;
                varying vec2 vTextureCoordinate;
                void main()
                {
                    vec2 normalized = vec2(
                        aPosition.x / uViewportSize.x * 2.0 - 1.0,
                        1.0 - aPosition.y / uViewportSize.y * 2.0);
                    gl_Position = vec4(normalized, 0.0, 1.0);
                    vTextureCoordinate = aTextureCoordinate;
                }
                """;
            const string CompatibilityFragment = """
                uniform sampler2D uTagTexture;
                uniform float uAlpha;
                varying vec2 vTextureCoordinate;
                void main()
                {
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
        /// tracks the avatar's presented (dead-reckoned) head, has a fixed world height clamped to a
        /// 20-52 DIP pixel range, fades over the last fifth of the draw distance, and is skipped for
        /// the self avatar, behind-camera points and off-screen points. World-geometry occlusion is
        /// intentionally not tested, matching the official viewer's HUD-depth name tags.
        /// </summary>
        private void DrawNameTags(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            if ((ShowNameTags == false && ShowHoverText == false) || pixelWidth <= 0 || pixelHeight <= 0)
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
            var avatars = _nameTagAvatars;
            scene.CaptureAvatarForest(avatars);
            if (ReferenceEquals(_remoteSkin.State.Layout, _nameTagRigidSlotLayout) == false)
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
                avatars,
                _remoteSkin.State,
                _nameTagRigidSlots,
                _nameTagHeadHeights);
            var drawDistance = GetDrawDistance();
            var pixelScale = Bounds.Width > 0.5 ? pixelWidth / (float)Bounds.Width : 1f;
            var now = Stopwatch.GetTimestamp();
            if (now < _nameTagRasterRetryAfter)
            {
                return;
            }

            var items = _nameTagDrawItems;
            items.Clear();
            if (ShowNameTags && directory is { Count: > 0 } tags)
            {
                foreach (var avatar in avatars)
                {
                    if (avatar.Shape != WorldPrimitiveShape.Avatar
                        || avatar.Id == selfId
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
                    var distance = Vector3.Distance(headPosition, cameraRender);
                    var alpha = WorldAvatarNameTagLayout.FadeAlpha(distance, drawDistance);
                    if (alpha <= 0.01f
                        || WorldAvatarNameTagLayout.TryProjectToScreen(
                            headPosition,
                            viewProjection,
                            pixelWidth,
                            pixelHeight,
                            out var screen) == false)
                    {
                        continue;
                    }

                    var height = WorldAvatarNameTagLayout.HeightPixelsForDistance(distance, pixelHeight, pixelScale);
                    if (GetOrCreateNameTagTexture(api, avatar.Id, tag, pixelScale, now) is not { } texture)
                    {
                        continue;
                    }

                    var width = height * texture.Width / Math.Max(1, texture.Height);
                    if (screen.X + width * 0.5f < 0
                        || screen.X - width * 0.5f > pixelWidth
                        || screen.Y < 0
                        || screen.Y - height > pixelHeight)
                    {
                        continue;
                    }

                    var tagLeft = screen.X - width * 0.5f;
                    var tagTop = screen.Y - height - WorldAvatarNameTagLayout.VerticalScreenOffsetPixels;
                    items.Add(new NameTagDrawItem(
                        avatar.Id,
                        texture.Handle,
                        tagLeft,
                        tagTop,
                        width,
                        height,
                        alpha,
                        distance));

                    // Nearby-chat bubble lines sit just below the name tag, like LLVOAvatar's chat
                    // lines under the name text. The line fades in three steps over BUBBLE_CHAT_TIME
                    // as the official color ramp does (new -> normal -> old).
                    if (ShowChatBubbles
                        && ChatBubbleDirectory is { Count: > 0 } chatDirectory
                        && chatDirectory.TryGet(avatar.Id, out var bubble)
                        && bubble.Text.Length > 0)
                    {
                        var age = (DateTimeOffset.UtcNow - bubble.UpdatedAt).TotalSeconds;
                        var chatFade = age < 8 ? 1f : age < 16 ? 0.78f : 0.55f;
                        var chatColor = new Vector4(0.86f, 0.9f, 1f, 1f);
                        var chatColorKey = (PackColorByte(chatColor.X) << 24)
                            | (PackColorByte(chatColor.Y) << 16)
                            | (PackColorByte(chatColor.Z) << 8)
                            | PackColorByte(chatColor.W);
                        if (GetOrCreateHoverTextTexture(api, bubble.Text, chatColor, chatColorKey, pixelScale, now) is { } bubbleTexture)
                        {
                            var bubbleHeight = (float)Math.Max(1, bubbleTexture.Height);
                            var bubbleWidth = bubbleHeight * bubbleTexture.Width / Math.Max(1, bubbleTexture.Height);
                            items.Add(new NameTagDrawItem(
                                avatar.Id,
                                bubbleTexture.Handle,
                                tagLeft + ((width - bubbleWidth) * 0.5f),
                                tagTop + height + 2f,
                                bubbleWidth,
                                bubbleHeight,
                                alpha * chatFade,
                                distance + 0.001f));
                        }
                    }
                }
            }

            if (ShowHoverText)
            {
                CollectHoverTextItems(api, scene, cameraRender, viewProjection, pixelWidth, pixelHeight, pixelScale, now, items);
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
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Disable(OpenGlApi.CullFaceCapability);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.One, OpenGlApi.OneMinusSourceAlpha);
            api.UseProgram(_nameTagProgram);
            api.Uniform2f(_nameTagViewportLocation, pixelWidth, pixelHeight);
            api.Uniform1i(_nameTagTextureLocation, 0);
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
                api.DrawArrays(OpenGlApi.Triangles, firstVertex, 6);
                firstVertex += 6;
            }

            // Restore the state the next frame's scene pass expects and drop the material binding
            // cache, which does not know about the textures bound directly above.
            api.BindVertexArray(_vertexArray);
            api.DepthMask(true);
            api.Enable(OpenGlApi.DepthTest);
            api.Enable(OpenGlApi.CullFaceCapability);
            api.Disable(OpenGlApi.Blend);
            _activeMaterialTextureUnit = -1;
            InvalidateMaterialTextureBindings();
            PruneNameTagTextures(api, now);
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
        /// Collects the llSetText quads. The anchor and fade follow the official viewer: render
        /// position + scale.z * 0.6 (LLViewerObject::updateText) and LLHUDText's 8 m fade distance with
        /// a 4 m range. The list of objects with text is rebuilt only when the scene revision changes.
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
            if (version.Revision != _hoverTextRevision || version.Generation != _hoverTextGeneration)
            {
                _hoverTextRevision = version.Revision;
                _hoverTextGeneration = version.Generation;
                _hoverTextObjects.Clear();
                var snapshot = scene.Capture(includeAttachmentState: false);
                foreach (var worldObject in snapshot.Objects)
                {
                    if (worldObject.HoverText is { Length: > 0 }
                        && worldObject.Shape != WorldPrimitiveShape.Avatar
                        && worldObject.AttachmentPoint == 0)
                    {
                        _hoverTextObjects.Add(worldObject);
                    }
                }
            }

            foreach (var worldObject in _hoverTextObjects)
            {
                var text = worldObject.HoverText;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var anchor = SecondLifeCoordinates.ToRenderPosition(
                    worldObject.Position + new Vector3(0, 0, worldObject.Scale.Z * 0.6f));
                var distance = Vector3.Distance(anchor, cameraRender);
                var alpha = Math.Clamp(1f - ((distance - 8f) / 4f), 0f, 1f);
                if (alpha <= 0.01f
                    || WorldAvatarNameTagLayout.TryProjectToScreen(
                        anchor,
                        viewProjection,
                        pixelWidth,
                        pixelHeight,
                        out var screen) == false)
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
                    distance));
            }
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
            _nameTagVertexArray = 0;
            _nameTagVertexBuffer = 0;
            _nameTagShaderFailed = false;
            _nameTagLastPruneTimestamp = 0;
            _nameTagRasterRetryAfter = 0;
            _nameTagTextures.Clear();
            _nameTagAvatars.Clear();
            _nameTagDrawItems.Clear();
            _nameTagRigidSlots.Clear();
            _nameTagHeadHeights.Clear();
            _nameTagRigidSlotLayout = null;
            _hoverTextTextures.Clear();
            _hoverTextObjects.Clear();
            _hoverTextRevision = -1;
            _hoverTextGeneration = -1;
        }
    }
}

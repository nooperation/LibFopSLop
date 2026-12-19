using System.Globalization;
using System.Numerics;
using Avalonia;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The world map tracker's beacon (TB1, LLTracker::renderBeacon / drawBeacon / drawMarker, lltracker.cpp:493-812).
    /// Two camera-facing 2 m strips at the target: red (MapTrackColor) from the target up to 5020 m and blue
    /// (MapTrackColorUnder) from 0 m up to it, solid at the centre line and transparent at the edges, fogged toward the
    /// horizon colour by distance and at most half opaque; depth-tested without depth writes, unculled. A white
    /// "name / N m" label ignores depth (LLHUDText with z-compare off), and an arrow on the UI layer points at the
    /// target from 64 x 32 px inside it, or from the screen edge when it is off screen. The CheesyBeacon pulse and
    /// shockwave (off by default) are not drawn, so each strip is two quads; the 24 vertices upload only when the
    /// target, camera side axis or colours change.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const float TrackerBeaconMaxHeight = 5020f;  // MAX_HEIGHT (:495)
        private const float TrackerFadeDistance = 3f;        // FADE_DIST (:632)
        private const float TrackerArrowSize = 32f;          // HUD_ARROW_SIZE (:74)
        private const int TrackerBeaconFloats = 24 * 9;
        private static readonly Vector3 TrackerColor = new(1f, 0f, 0f);       // MapTrackColor = Red
        private static readonly Vector3 TrackerColorUnder = new(0f, 0f, 1f);  // MapTrackColorUnder = Blue

        public static readonly StyledProperty<WorldTrackerBeaconState?> TrackerBeaconProperty =
            AvaloniaProperty.Register<WorldViewport, WorldTrackerBeaconState?>(nameof(TrackerBeacon));

        private readonly float[] _trackerBeaconVertices = new float[TrackerBeaconFloats];
        private readonly float[] _trackerArrowVertices = new float[9 * 2];
        private uint _trackerBeaconVertexArray;
        private uint _trackerBeaconVertexBuffer;
        private uint _trackerWhiteTexture;
        private uint _trackerArrowVertexArray;
        private uint _trackerArrowVertexBuffer;
        private (Vector3 Position, Vector2 Left, Vector4 Over, Vector4 Under) _trackerBeaconUploaded;
        private bool _trackerBeaconHasUpload;
        private float _trackerLastDistance = float.NaN;
        private Vector2 _trackerArrowCenter;
        private float _trackerArrowAngle;
        private bool _trackerArrowVisible;

        public WorldTrackerBeaconState? TrackerBeacon
        {
            get => GetValue(TrackerBeaconProperty);
            set => SetValue(TrackerBeaconProperty, value);
        }

        /// <summary>Diagnostics: the last drawn beacon distance (camera to target, m), arrow centre (px, y up) and angle.</summary>
        internal (bool Drawn, float Distance, Vector2 ArrowCenter, float ArrowAngleDegrees, bool ArrowVisible) TrackerBeaconSnapshot =>
            (TrackerBeacon is not null && float.IsNaN(_trackerLastDistance) == false, _trackerLastDistance, _trackerArrowCenter, _trackerArrowAngle * 180f / MathF.PI, _trackerArrowVisible);

        private void DrawTrackerBeacon(OpenGlApi api, Matrix4x4 viewProjection, Vector3 cameraRender, Vector3 cameraFocusRender, float farClip)
        {
            _trackerLastDistance = float.NaN;
            if (TrackerBeacon is not { } beacon || _banLineProgram == 0 || farClip <= 0)
            {
                return;
            }

            var camera = SecondLifeCoordinates.ToSecondLifePosition(cameraRender);
            var distance = Vector3.Distance(beacon.Position, camera);
            _trackerLastDistance = distance;

            // renderBeacon (:615-634): fog toward the sky colour with distance, alpha from the fade distance.
            var colorFraction = distance > 0.99f * farClip ? 0.4f : 1f - (0.6f * (distance / farClip));
            var alpha = Math.Clamp((distance - TrackerFadeDistance) / TrackerFadeDistance, 0.2f, 0.5f);
            var fog = _environmentHorizonColor;
            var over = new Vector4((colorFraction * TrackerColor) + ((1 - colorFraction) * fog), alpha);
            var under = new Vector4((colorFraction * TrackerColorUnder) + ((1 - colorFraction) * fog), alpha);

            // The strips widen along the camera's left axis, flattened to the ground plane (drawBeacon, :525-529).
            var forward = SecondLifeCoordinates.ToSecondLifeDirection(cameraFocusRender - cameraRender);
            var left = new Vector2(-forward.Y, forward.X);
            left = left.LengthSquared() > 1e-8f ? Vector2.Normalize(left) : Vector2.UnitY;
            // Quantize so slow camera drift does not re-upload every frame.
            left = new Vector2(MathF.Round(left.X * 256f) / 256f, MathF.Round(left.Y * 256f) / 256f);

            if (EnsureTrackerBeaconResources(api) == false)
            {
                return;
            }

            var key = (beacon.Position, left, over, under);
            if (_trackerBeaconHasUpload == false || key != _trackerBeaconUploaded)
            {
                BuildTrackerBeacon(beacon.Position, left, over, under);
                api.BindVertexArray(_trackerBeaconVertexArray);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _trackerBeaconVertexBuffer);
                UploadArray(api, OpenGlApi.ArrayBuffer, _trackerBeaconVertices, OpenGlApi.DynamicDraw);
                _trackerBeaconUploaded = key;
                _trackerBeaconHasUpload = true;
            }

            api.UseProgram(_banLineProgram);
            api.UniformMatrix4fv(_banLineViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _trackerWhiteTexture);
            api.Uniform1i(_banLineTextureLocation, 0);
            api.BindVertexArray(_trackerBeaconVertexArray);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            api.DrawArrays(OpenGlApi.Triangles, 0, 24);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        /// <summary>Fills the 24 vertices: the over (target to 5020 m) and under (0 m to target) strips, two quads each.</summary>
        private void BuildTrackerBeacon(Vector3 target, Vector2 left, Vector4 over, Vector4 under)
        {
            var offset = 0;
            AppendStrip(target.Z, Math.Max(target.Z, TrackerBeaconMaxHeight), over);
            AppendStrip(0f, target.Z, under);

            void AppendStrip(float bottom, float top, Vector4 color)
            {
                foreach (var side in stackalloc float[] { -1f, 1f })
                {
                    var edge = new Vector2(target.X + (left.X * side), target.Y + (left.Y * side));
                    // col_edge = colour * (0, 0, 0, 0) with the pulse off: transparent at the edges.
                    Vertex(edge.X, edge.Y, bottom, default);
                    Vertex(target.X, target.Y, bottom, color);
                    Vertex(target.X, target.Y, top, color);
                    Vertex(edge.X, edge.Y, bottom, default);
                    Vertex(target.X, target.Y, top, color);
                    Vertex(edge.X, edge.Y, top, default);
                }
            }

            void Vertex(float x, float y, float z, Vector4 color)
            {
                var render = SecondLifeCoordinates.ToRenderPosition(new Vector3(x, y, z));
                _trackerBeaconVertices[offset++] = render.X;
                _trackerBeaconVertices[offset++] = render.Y;
                _trackerBeaconVertices[offset++] = render.Z;
                _trackerBeaconVertices[offset++] = color.X;
                _trackerBeaconVertices[offset++] = color.Y;
                _trackerBeaconVertices[offset++] = color.Z;
                _trackerBeaconVertices[offset++] = color.W;
                _trackerBeaconVertices[offset++] = 0.5f;
                _trackerBeaconVertices[offset++] = 0.5f;
            }
        }

        private bool EnsureTrackerBeaconResources(OpenGlApi api)
        {
            if (_trackerBeaconVertexArray != 0)
            {
                return true;
            }

            api.GenVertexArrays(1, out _trackerBeaconVertexArray);
            api.GenBuffers(1, out _trackerBeaconVertexBuffer);
            api.BindVertexArray(_trackerBeaconVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _trackerBeaconVertexBuffer);
            const int stride = 9 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(3);
            api.VertexAttribPointer(3, 4, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.EnableVertexAttribArray(2);
            api.VertexAttribPointer(2, 2, OpenGlApi.Float, false, stride, new IntPtr(7 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
            _trackerWhiteTexture = CreateTrackerWhiteTexture(api);
            _trackerBeaconHasUpload = false;
            return true;
        }

        private static uint CreateTrackerWhiteTexture(OpenGlApi api)
        {
            api.GenTextures(1, out var texture);
            api.BindTexture(OpenGlApi.Texture2D, texture);
            var pixels = new byte[] { 255, 255, 255, 255 };
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                api.TexImage2D(OpenGlApi.Texture2D, 0, OpenGlApi.Rgba, 1, 1, 0, OpenGlApi.Rgba, OpenGlApi.UnsignedByte, handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }

            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, (int)OpenGlApi.Nearest);
            api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, (int)OpenGlApi.Nearest);
            return texture;
        }

        /// <summary>
        /// The UI arrow (drawMarker, :729-812): the target projected (clamped) to the window, or to its edge when behind
        /// the camera, pulled 64 x 32 px back toward the window centre and rotated to point at it.
        /// </summary>
        private void DrawTrackerArrow(OpenGlApi api, int framebuffer, int pixelWidth, int pixelHeight)
        {
            _trackerArrowVisible = false;
            if (TrackerBeacon is not { } beacon || _rectSelectOverlayProgram == 0 || pixelWidth <= 2 * TrackerArrowSize
                || pixelHeight <= 2 * TrackerArrowSize || _renderedViewProjection is not { } viewProjection)
            {
                return;
            }

            var clip = Vector4.Transform(new Vector4(SecondLifeCoordinates.ToRenderPosition(beacon.Position), 1f), viewProjection);
            if (MathF.Abs(clip.W) < 1e-6f)
            {
                return;
            }

            // projectPosAgentToScreen with CLAMP, else projectPosAgentToScreenEdge: behind the camera the direction flips.
            var ndc = new Vector2(clip.X, clip.Y) / MathF.Abs(clip.W);
            if (clip.W < 0)
            {
                var extent = MathF.Max(MathF.Abs(ndc.X), MathF.Abs(ndc.Y));
                ndc = extent > 1e-6f ? ndc / extent : new Vector2(0f, -1f);
            }

            ndc = Vector2.Clamp(ndc, new Vector2(-1f), new Vector2(1f));
            var width = (float)pixelWidth;
            var height = (float)pixelHeight;
            // HUD_ARROW_SIZE is in UI points; the framebuffer is in device pixels.
            var arrowSize = TrackerArrowSize * (Bounds.Width > 1 ? (float)(pixelWidth / Bounds.Width) : 1f);
            var centerX = MathF.Truncate(0.5f * width);
            var centerY = MathF.Truncate(0.5f * height);
            var x = ((ndc.X + 1f) * 0.5f * width) - centerX;
            var y = ((ndc.Y + 1f) * 0.5f * height) - centerY;
            var distance = MathF.Sqrt((x * x) + (y * y));
            var half = MathF.Truncate(0.5f * arrowSize);
            if (distance > 0f)
            {
                var targetX = x + centerX - (2f * arrowSize * (x / distance));
                var targetY = y + centerY - (arrowSize * (y / distance));
                var clampedX = Math.Clamp(targetX, half, width - half);
                var clampedY = Math.Clamp(targetY, half, height - half);
                var slope = x != 0f ? y / x : float.PositiveInfinity;
                var windowRatio = (height - arrowSize) / (width - arrowSize);
                if (MathF.Abs(slope) > windowRatio)
                {
                    if (clampedY != targetY && float.IsFinite(slope))
                    {
                        clampedX = ((clampedY - centerY) / slope) + centerX;
                    }
                }
                else if (clampedX != targetX)
                {
                    clampedY = ((clampedX - centerX) * slope) + centerY;
                }

                _trackerArrowCenter = new Vector2(MathF.Truncate(clampedX), MathF.Truncate(clampedY));
                _trackerArrowAngle = MathF.Atan2(y, x);
            }

            // direction_arrow.tga as geometry: a head and a shaft pointing along +x, then rotated and placed.
            ReadOnlySpan<Vector2> shape =
            [
                new(16f, 0f), new(-2f, 11f), new(-2f, -11f),
                new(-14f, -4f), new(-2f, -4f), new(-2f, 4f),
                new(-14f, -4f), new(-2f, 4f), new(-14f, 4f),
            ];
            var cos = MathF.Cos(_trackerArrowAngle);
            var sin = MathF.Sin(_trackerArrowAngle);
            var scale = arrowSize / 32f;
            for (var index = 0; index < shape.Length; index++)
            {
                var point = shape[index] * scale;
                var px = _trackerArrowCenter.X + (point.X * cos) - (point.Y * sin);
                var py = _trackerArrowCenter.Y + (point.X * sin) + (point.Y * cos);
                _trackerArrowVertices[index * 2] = (px / width * 2f) - 1f;
                _trackerArrowVertices[(index * 2) + 1] = (py / height * 2f) - 1f;
            }

            if (_trackerArrowVertexArray == 0)
            {
                api.GenVertexArrays(1, out _trackerArrowVertexArray);
                api.GenBuffers(1, out _trackerArrowVertexBuffer);
                api.BindVertexArray(_trackerArrowVertexArray);
                api.BindBuffer(OpenGlApi.ArrayBuffer, _trackerArrowVertexBuffer);
                api.EnableVertexAttribArray(0);
                api.VertexAttribPointer(0, 2, OpenGlApi.Float, false, 2 * sizeof(float), IntPtr.Zero);
            }

            api.BindFramebuffer(OpenGlApi.Framebuffer, checked((uint)framebuffer));
            api.Viewport(0, 0, pixelWidth, pixelHeight);
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            api.UseProgram(_rectSelectOverlayProgram);
            api.BindVertexArray(_trackerArrowVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _trackerArrowVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, _trackerArrowVertices, OpenGlApi.DynamicDraw);
            api.Uniform4f(_rectSelectOverlayColorLocation, TrackerColor.X, TrackerColor.Y, TrackerColor.Z, 1f);
            api.DrawArrays(OpenGlApi.Triangles, 0, 9);
            SetCullFace(api, true);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthMask(true);
            api.Disable(OpenGlApi.Blend);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
            _trackerArrowVisible = true;
        }

        /// <summary>The beacon's "name / N m" label in the name-tag batch: white, z-compare off (renderBeacon, :646-660).</summary>
        private void CollectTrackerBeaconLabel(
            OpenGlApi api,
            Vector3 cameraRender,
            Matrix4x4 viewProjection,
            int pixelWidth,
            int pixelHeight,
            float pixelScale,
            long now,
            List<NameTagDrawItem> items)
        {
            if (TrackerBeacon is not { } beacon)
            {
                return;
            }

            var anchor = SecondLifeCoordinates.ToRenderPosition(beacon.Position);
            var distance = Vector3.Distance(anchor, cameraRender);
            if (WorldAvatarNameTagLayout.TryProjectToScreen(anchor, viewProjection, pixelWidth, pixelHeight, out var screen, out var windowDepth) == false)
            {
                return;
            }

            var text = beacon.Label + "\n" + distance.ToString("0", CultureInfo.InvariantCulture) + " m";
            var white = Vector4.One;
            if (GetOrCreateHoverTextTexture(api, text, white, 0xFFFFFFFFu, pixelScale, now) is not { } texture)
            {
                return;
            }

            var height = (float)Math.Max(1, texture.Height);
            var width = height * texture.Width / Math.Max(1, texture.Height);
            items.Add(new NameTagDrawItem(
                Guid.Empty,
                texture.Handle,
                screen.X - (width * 0.5f),
                screen.Y - (height * 0.5f),
                width,
                height,
                Math.Clamp((distance - TrackerFadeDistance) / TrackerFadeDistance, 0.2f, 1f),
                distance,
                windowDepth,
                false));
        }

        private void DeleteTrackerBeaconResources(OpenGlApi api)
        {
            if (_trackerBeaconVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _trackerBeaconVertexBuffer);
                _trackerBeaconVertexBuffer = 0;
            }

            if (_trackerBeaconVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _trackerBeaconVertexArray);
                _trackerBeaconVertexArray = 0;
            }

            if (_trackerArrowVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _trackerArrowVertexBuffer);
                _trackerArrowVertexBuffer = 0;
            }

            if (_trackerArrowVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _trackerArrowVertexArray);
                _trackerArrowVertexArray = 0;
            }

            if (_trackerWhiteTexture != 0)
            {
                api.DeleteTextures(1, ref _trackerWhiteTexture);
                _trackerWhiteTexture = 0;
            }

            _trackerBeaconHasUpload = false;
        }
    }
}

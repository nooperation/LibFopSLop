using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// The Beacons floater's "Show direction to: Sun / Moon" markers, port of
    /// LLSky::addSunMoonBeacons / LLSky::renderSunMoonBeacons (newview/llsky.cpp:231-245,
    /// newview/llglsandbox.cpp:798-825): a 50 m line from the agent toward the light, with a 0.5 m
    /// cross at the agent and a 2 m cross at the end, drawn depth-disabled at half the preference
    /// alpha. Width is rendered as screen-space ribbons like the object beacons.
    /// </summary>
    public sealed partial class WorldViewport
    {
        private const float SkyBeaconLength = 50f;
        private const float SkyBeaconStartCrossHalfExtent = 0.5f;
        private const float SkyBeaconEndCrossHalfExtent = 2f;
        private const float SkyBeaconWidthPixels = 2f;
        // llsky.cpp passes (1, 0.5, 0, 0.5) and (1, 0, 0.8, 0.5); renderSunMoonBeacons halves alpha.
        private static readonly Vector4 SunBeaconColor = new(1f, 0.5f, 0f, 0.25f);
        private static readonly Vector4 MoonBeaconColor = new(1f, 0f, 0.8f, 0.25f);

        public static readonly StyledProperty<bool> ShowSunBeaconProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowSunBeacon));

        public static readonly StyledProperty<bool> ShowMoonBeaconProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowMoonBeacon));

        private readonly List<float> _skyBeaconScratch = [];
        private readonly List<(Vector4 Color, int FirstVertex, int VertexCount)> _skyBeaconGroups = [];
        private float[] _skyBeaconVertexData = [];
        private uint _skyBeaconVertexArray;
        private uint _skyBeaconVertexBuffer;
        private int _skyBeaconLastVertexCount;

        public bool ShowSunBeacon
        {
            get => GetValue(ShowSunBeaconProperty);
            set => SetValue(ShowSunBeaconProperty, value);
        }

        public bool ShowMoonBeacon
        {
            get => GetValue(ShowMoonBeaconProperty);
            set => SetValue(ShowMoonBeaconProperty, value);
        }

        internal bool SkyBeaconEnabled => ShowSunBeacon || ShowMoonBeacon;
        internal int SkyBeaconVertexCount => _skyBeaconLastVertexCount;
        internal int SkyBeaconGroupCount => _skyBeaconGroups.Count;

        private void DrawSkyBeacons(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition,
            int pixelHeight)
        {
            if ((ShowSunBeacon == false && ShowMoonBeacon == false)
                || _selectionProgram == 0
                || pixelHeight <= 0)
            {
                return;
            }

            var (selfAvatarId, selfPose) = Scene?.CaptureSelfAvatarPresentation() ?? (Guid.Empty, null);
            var agentPosition = selfPose is { } pose
                ? SecondLifeCoordinates.ToRenderPosition(pose.Position)
                : Scene is { } scene
                    && selfAvatarId != Guid.Empty
                    && scene.TryGetObject(selfAvatarId, out var selfAvatar)
                    && selfAvatar is not null
                        ? SecondLifeCoordinates.ToRenderPosition(selfAvatar.Position)
                        : cameraPosition;

            _skyBeaconScratch.Clear();
            _skyBeaconGroups.Clear();
            if (ShowSunBeacon)
            {
                AppendSkyBeacon(agentPosition, _environmentSunDirection, SunBeaconColor, cameraPosition, pixelHeight);
            }

            if (ShowMoonBeacon)
            {
                AppendSkyBeacon(agentPosition, _environmentMoonDirection, MoonBeaconColor, cameraPosition, pixelHeight);
            }

            if (_skyBeaconGroups.Count == 0 || EnsureSkyBeaconResources(api) == false)
            {
                _skyBeaconLastVertexCount = 0;
                return;
            }

            UploadSkyBeaconGeometry(api);
            _skyBeaconLastVertexCount = _skyBeaconScratch.Count / 6;

            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.BindVertexArray(_skyBeaconVertexArray);
            // renderSunMoonBeacons runs in the depth-disabled UI pass.
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            foreach (var group in _skyBeaconGroups)
            {
                api.Uniform4f(
                    _selectionColorLocation,
                    group.Color.X,
                    group.Color.Y,
                    group.Color.Z,
                    group.Color.W);
                api.DrawArrays(OpenGlApi.Triangles, group.FirstVertex, group.VertexCount);
            }

            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private void AppendSkyBeacon(
            Vector3 start,
            Vector3 direction,
            Vector4 color,
            Vector3 camera,
            int pixelHeight)
        {
            if (direction.LengthSquared() < 0.000001f)
            {
                return;
            }

            var firstVertex = _skyBeaconScratch.Count / 6;
            var end = start + (Vector3.Normalize(direction) * SkyBeaconLength);
            AppendSkyBeaconCross(start, SkyBeaconStartCrossHalfExtent, camera, pixelHeight);
            AppendSkyBeaconCross(end, SkyBeaconEndCrossHalfExtent, camera, pixelHeight);
            WorldDebugBeaconGeometry.AppendRibbon(
                _skyBeaconScratch,
                start,
                end,
                camera,
                _currentFieldOfView,
                pixelHeight,
                SkyBeaconWidthPixels);
            var vertexCount = (_skyBeaconScratch.Count / 6) - firstVertex;
            if (vertexCount > 0)
            {
                _skyBeaconGroups.Add((color, firstVertex, vertexCount));
            }
        }

        private void AppendSkyBeaconCross(Vector3 position, float halfExtent, Vector3 camera, int pixelHeight)
        {
            ReadOnlySpan<Vector3> axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
            foreach (var axis in axes)
            {
                WorldDebugBeaconGeometry.AppendRibbon(
                    _skyBeaconScratch,
                    position - (axis * halfExtent),
                    position + (axis * halfExtent),
                    camera,
                    _currentFieldOfView,
                    pixelHeight,
                    SkyBeaconWidthPixels);
            }
        }

        private bool EnsureSkyBeaconResources(OpenGlApi api)
        {
            if (_skyBeaconVertexArray != 0)
            {
                return true;
            }

            api.GenVertexArrays(1, out _skyBeaconVertexArray);
            api.GenBuffers(1, out _skyBeaconVertexBuffer);
            api.BindVertexArray(_skyBeaconVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _skyBeaconVertexBuffer);
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
            return true;
        }

        private void UploadSkyBeaconGeometry(OpenGlApi api)
        {
            if (_skyBeaconVertexData.Length < _skyBeaconScratch.Count)
            {
                _skyBeaconVertexData = new float[Math.Max(_skyBeaconScratch.Count, _skyBeaconVertexData.Length * 2)];
            }

            _skyBeaconScratch.CopyTo(_skyBeaconVertexData);
            api.BindVertexArray(_skyBeaconVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _skyBeaconVertexBuffer);
            // The draw count covers only the used prefix; uploading the pooled tail is harmless and
            // avoids allocating an exactly-sized array every frame.
            UploadArray(api, OpenGlApi.ArrayBuffer, _skyBeaconVertexData, OpenGlApi.DynamicDraw);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteSkyBeaconResources(OpenGlApi api)
        {
            if (_skyBeaconVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _skyBeaconVertexBuffer);
                _skyBeaconVertexBuffer = 0;
            }

            if (_skyBeaconVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _skyBeaconVertexArray);
                _skyBeaconVertexArray = 0;
            }

            _skyBeaconLastVertexCount = 0;
            _skyBeaconGroups.Clear();
        }
    }
}

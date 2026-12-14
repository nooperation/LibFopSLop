using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// View &gt; Show Reflection Probe Volumes (official RenderReflectionProbeVolumes): outlines each
    /// active reflection probe's oriented influence volume. The official deferred debug pass tints
    /// the volumes screen-space; this renderer draws depth-disabled boxes in the probe axes so the
    /// extents and orientation are directly inspectable. Yellow = box, cyan = sphere, magenta = mirror.
    /// </summary>
    public sealed partial class WorldViewport
    {
        public static readonly StyledProperty<bool> ShowReflectionProbeVolumesProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowReflectionProbeVolumes));

        private static readonly Vector4 ProbeBoxColor = new(1f, 1f, 0f, 0.6f);
        private static readonly Vector4 ProbeSphereColor = new(0.3f, 0.9f, 1f, 0.6f);
        private static readonly Vector4 ProbeMirrorColor = new(1f, 0f, 1f, 0.6f);

        private readonly List<float> _probeVolumeScratch = [];
        private readonly List<(Vector4 Color, int FirstVertex, int VertexCount)> _probeVolumeGroups = [];
        private float[] _probeVolumeVertexData = [];
        private uint _probeVolumeVertexArray;
        private uint _probeVolumeVertexBuffer;
        private int _probeVolumeCount;

        public bool ShowReflectionProbeVolumes
        {
            get => GetValue(ShowReflectionProbeVolumesProperty);
            set => SetValue(ShowReflectionProbeVolumesProperty, value);
        }

        internal int ReflectionProbeVolumeCount => _probeVolumeCount;

        private void DrawReflectionProbeVolumes(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            Vector3 cameraPosition,
            int pixelHeight)
        {
            _probeVolumeCount = 0;
            if (ShowReflectionProbeVolumes == false
                || _selectionProgram == 0
                || _activeMesh?.ReflectionProbes is not { Count: > 0 } probes
                || pixelHeight <= 0)
            {
                return;
            }

            _probeVolumeScratch.Clear();
            _probeVolumeGroups.Clear();
            foreach (var probe in probes)
            {
                var firstVertex = _probeVolumeScratch.Count / 6;
                AppendProbeVolumeBox(probe, cameraPosition, pixelHeight);
                var vertexCount = (_probeVolumeScratch.Count / 6) - firstVertex;
                if (vertexCount == 0)
                {
                    continue;
                }

                _probeVolumeGroups.Add((
                    probe.IsMirror ? ProbeMirrorColor : probe.IsBox ? ProbeBoxColor : ProbeSphereColor,
                    firstVertex,
                    vertexCount));
                _probeVolumeCount++;
            }

            if (_probeVolumeGroups.Count == 0 || EnsureProbeVolumeResources(api) == false)
            {
                return;
            }

            UploadProbeVolumeGeometry(api);
            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.BindVertexArray(_probeVolumeVertexArray);
            // The official volume debug pass disables depth (LLGLDepthTest depth(GL_FALSE)).
            api.Disable(OpenGlApi.DepthTest);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);
            foreach (var group in _probeVolumeGroups)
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

        private void AppendProbeVolumeBox(WorldReflectionProbe probe, Vector3 camera, int pixelHeight)
        {
            var x = probe.AxisX * probe.Extents.X;
            var y = probe.AxisY * probe.Extents.Y;
            var z = probe.AxisZ * probe.Extents.Z;
            var corners = new Vector3[8];
            for (var index = 0; index < 8; index++)
            {
                corners[index] = probe.Position
                    + (x * ((index & 1) == 0 ? -1f : 1f))
                    + (y * ((index & 2) == 0 ? -1f : 1f))
                    + (z * ((index & 4) == 0 ? -1f : 1f));
            }

            ReadOnlySpan<(int A, int B)> edges =
            [
                (0, 1), (1, 3), (3, 2), (2, 0),
                (4, 5), (5, 7), (7, 6), (6, 4),
                (0, 4), (1, 5), (2, 6), (3, 7),
            ];
            foreach (var (a, b) in edges)
            {
                WorldDebugBeaconGeometry.AppendRibbon(
                    _probeVolumeScratch,
                    corners[a],
                    corners[b],
                    camera,
                    _currentFieldOfView,
                    pixelHeight,
                    2f);
            }
        }

        private bool EnsureProbeVolumeResources(OpenGlApi api)
        {
            if (_probeVolumeVertexArray != 0)
            {
                return true;
            }

            api.GenVertexArrays(1, out _probeVolumeVertexArray);
            api.GenBuffers(1, out _probeVolumeVertexBuffer);
            api.BindVertexArray(_probeVolumeVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _probeVolumeVertexBuffer);
            const int stride = 6 * sizeof(float);
            api.EnableVertexAttribArray(0);
            api.VertexAttribPointer(0, 3, OpenGlApi.Float, false, stride, IntPtr.Zero);
            api.EnableVertexAttribArray(1);
            api.VertexAttribPointer(1, 3, OpenGlApi.Float, false, stride, new IntPtr(3 * sizeof(float)));
            api.BindVertexArray(_vertexArray);
            return true;
        }

        private void UploadProbeVolumeGeometry(OpenGlApi api)
        {
            if (_probeVolumeVertexData.Length < _probeVolumeScratch.Count)
            {
                _probeVolumeVertexData = new float[Math.Max(_probeVolumeScratch.Count, _probeVolumeVertexData.Length * 2)];
            }

            _probeVolumeScratch.CopyTo(_probeVolumeVertexData);
            api.BindVertexArray(_probeVolumeVertexArray);
            api.BindBuffer(OpenGlApi.ArrayBuffer, _probeVolumeVertexBuffer);
            UploadArray(api, OpenGlApi.ArrayBuffer, _probeVolumeVertexData, OpenGlApi.DynamicDraw);
            api.BindVertexArray(_vertexArray);
        }

        private void DeleteProbeVolumeResources(OpenGlApi api)
        {
            if (_probeVolumeVertexBuffer != 0)
            {
                api.DeleteBuffers(1, ref _probeVolumeVertexBuffer);
                _probeVolumeVertexBuffer = 0;
            }

            if (_probeVolumeVertexArray != 0)
            {
                api.DeleteVertexArrays(1, ref _probeVolumeVertexArray);
                _probeVolumeVertexArray = 0;
            }

            _probeVolumeCount = 0;
            _probeVolumeGroups.Clear();
        }
    }
}

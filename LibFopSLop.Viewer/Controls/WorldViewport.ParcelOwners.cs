using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// View &gt; Land Owners (ShowParcelOwners): tints terrain with the ParcelOverlay ownership image,
    /// port of LLDrawPoolTerrain::hilightParcelOwners / LLViewerParcelOverlay::updateOverlayTexture.
    /// The 64x64 RGBA texture is sampled in region space over the already-built terrain batches.
    /// </summary>
    public partial class WorldViewport
    {
        /// <summary>ShowParcelOwners (official default off): terrain ownership tint.</summary>
        public static readonly StyledProperty<bool> ShowParcelOwnersProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(ShowParcelOwners));

        private uint _parcelOwnersProgram;
        private int _parcelOwnersViewProjectionLocation = -1;
        private int _parcelOwnersPullLocation = -1;
        private int _parcelOwnersTextureLocation = -1;
        private uint _parcelOwnersTexture;
        private long _parcelOwnersOverlayRevision = -1;
        private int _parcelOwnersTerrainBatches;

        public bool ShowParcelOwners
        {
            get => GetValue(ShowParcelOwnersProperty);
            set => SetValue(ShowParcelOwnersProperty, value);
        }

        internal bool ParcelOwnersTextureReady => _parcelOwnersTexture != 0;
        internal int ParcelOwnersTerrainBatchCount => _parcelOwnersTerrainBatches;
        internal long ParcelOwnersOverlayRevision => _parcelOwnersOverlayRevision;

        private void DrawParcelOwners(OpenGlApi api, Matrix4x4 viewProjection, Vector3 eye, Vector3 focus)
        {
            if (ShowParcelOwners == false
                || _parcelOverlay is not { } overlay
                || Scene is not { } scene
                || EnsureParcelOwnersProgram(api) == false)
            {
                return;
            }

            if (_parcelOwnersOverlayRevision != overlay.Revision || _parcelOwnersTexture == 0)
            {
                UploadParcelOwnersTexture(api, overlay);
                _parcelOwnersOverlayRevision = overlay.Revision;
            }

            if (_parcelOwnersTexture == 0)
            {
                return;
            }

            var slEye = SecondLifeCoordinates.ToSecondLifePosition(eye);
            var cameraHeight = scene.TryGetLandHeight(slEye.X, slEye.Y, out var groundHeight)
                ? Math.Clamp(slEye.Z - groundHeight, 0f, 100f)
                : 0f;
            var forward = focus - eye;
            var pull = forward.LengthSquared() > 0.000001f
                ? -Vector3.Normalize(forward) * (0.01f * cameraHeight)
                : Vector3.Zero;
            pull.Y += 0.02f;

            api.UseProgram(_parcelOwnersProgram);
            api.UniformMatrix4fv(
                _parcelOwnersViewProjectionLocation,
                1,
                false,
                MatrixToOpenGlColumnMajor(viewProjection));
            api.Uniform3f(_parcelOwnersPullLocation, pull.X, pull.Y, pull.Z);
            api.Uniform1i(_parcelOwnersTextureLocation, 0);
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, _parcelOwnersTexture);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);

            var batches = 0;
            if (_staticMeshUsesCells == true)
            {
                foreach (var cell in _gpuStaticCells)
                {
                    var bound = false;
                    foreach (var batch in cell.Batches)
                    {
                        if (batch.IsTerrain == false || batch.IndexCount <= 0)
                        {
                            continue;
                        }

                        if (bound == false)
                        {
                            api.BindVertexArray(cell.VertexArray);
                            bound = true;
                        }

                        api.DrawElements(
                            OpenGlApi.Triangles,
                            batch.IndexCount,
                            OpenGlApi.UnsignedInt,
                            new IntPtr(batch.StartIndex * sizeof(uint)));
                        batches++;
                    }
                }
            }
            else if (_activeMesh is { } mesh)
            {
                api.BindVertexArray(_vertexArray);
                foreach (var batch in mesh.Batches)
                {
                    if (batch.IsTerrain == false || batch.IndexCount <= 0)
                    {
                        continue;
                    }

                    api.DrawElements(
                        OpenGlApi.Triangles,
                        batch.IndexCount,
                        OpenGlApi.UnsignedInt,
                        new IntPtr(batch.StartIndex * sizeof(uint)));
                    batches++;
                }
            }

            _parcelOwnersTerrainBatches = batches;
            api.ActiveTexture(OpenGlApi.Texture0);
            api.BindTexture(OpenGlApi.Texture2D, 0);
            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool EnsureParcelOwnersProgram(OpenGlApi api)
        {
            if (_parcelOwnersProgram != 0)
            {
                return true;
            }

            const string ModernVertex = """
                in vec3 aPosition;
                uniform mat4 uViewProjection;
                uniform vec3 uPull;
                out vec2 vRegionUv;
                void main()
                {
                    vRegionUv = vec2(aPosition.x, -aPosition.z) / 256.0;
                    gl_Position = uViewProjection * vec4(aPosition + uPull, 1.0);
                }
                """;
            const string ModernFragment = """
                uniform sampler2D uOverlayTexture;
                in vec2 vRegionUv;
                out vec4 outputColor;
                void main()
                {
                    vec4 color = texture(uOverlayTexture, vRegionUv);
                    if (color.a <= 0.001)
                    {
                        discard;
                    }
                    outputColor = color;
                }
                """;
            const string CompatibilityVertex = """
                attribute vec3 aPosition;
                uniform mat4 uViewProjection;
                uniform vec3 uPull;
                varying vec2 vRegionUv;
                void main()
                {
                    vRegionUv = vec2(aPosition.x, -aPosition.z) / 256.0;
                    gl_Position = uViewProjection * vec4(aPosition + uPull, 1.0);
                }
                """;
            const string CompatibilityFragment = """
                uniform sampler2D uOverlayTexture;
                varying vec2 vRegionUv;
                void main()
                {
                    vec4 color = texture2D(uOverlayTexture, vRegionUv);
                    if (color.a <= 0.001)
                    {
                        discard;
                    }
                    gl_FragColor = color;
                }
                """;

            var sources = new List<(string Name, string Vertex, string Fragment)>
            {
                ("GLSL ES 3.00", "#version 300 es\nprecision highp float;\n" + ModernVertex, "#version 300 es\nprecision highp float;\nprecision highp int;\n" + ModernFragment),
                ("GLSL ES 1.00", "#version 100\nprecision highp float;\n" + CompatibilityVertex, "#version 100\nprecision mediump float;\n" + CompatibilityFragment),
                ("GLSL 1.50", "#version 150\n" + ModernVertex, "#version 150\n" + ModernFragment),
                ("GLSL 1.20", "#version 120\n" + CompatibilityVertex, "#version 120\n" + CompatibilityFragment),
            };
            foreach (var source in sources)
            {
                try
                {
                    _parcelOwnersProgram = CreateLinkedProgram(api, source.Vertex, source.Fragment);
                    break;
                }
                catch (NotSupportedException)
                {
                }
            }

            if (_parcelOwnersProgram == 0)
            {
                return false;
            }

            _parcelOwnersViewProjectionLocation = api.GetUniformLocation(_parcelOwnersProgram, "uViewProjection");
            _parcelOwnersPullLocation = api.GetUniformLocation(_parcelOwnersProgram, "uPull");
            _parcelOwnersTextureLocation = api.GetUniformLocation(_parcelOwnersProgram, "uOverlayTexture");
            return true;
        }

        private void UploadParcelOwnersTexture(OpenGlApi api, ParcelOverlaySnapshot overlay)
        {
            if (_parcelOwnersTexture == 0)
            {
                api.GenTextures(1, out _parcelOwnersTexture);
            }

            var pixels = WorldParcelOwnershipTexture.Build(overlay.Cells);
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                api.ActiveTexture(OpenGlApi.Texture0);
                api.BindTexture(OpenGlApi.Texture2D, _parcelOwnersTexture);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMinFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureMagFilter, OpenGlApi.Linear);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapS, (int)OpenGlApi.ClampToEdge);
                api.TexParameteri(OpenGlApi.Texture2D, OpenGlApi.TextureWrapT, (int)OpenGlApi.ClampToEdge);
                api.TexImage2D(
                    OpenGlApi.Texture2D,
                    0,
                    OpenGlApi.Rgba,
                    WorldParcelOwnershipTexture.Size,
                    WorldParcelOwnershipTexture.Size,
                    0,
                    OpenGlApi.Rgba,
                    OpenGlApi.UnsignedByte,
                    handle.AddrOfPinnedObject());
            }
            finally
            {
                handle.Free();
            }
        }

        private void DeleteParcelOwnersResources(OpenGlApi api)
        {
            if (_parcelOwnersTexture != 0)
            {
                api.DeleteTextures(1, ref _parcelOwnersTexture);
                _parcelOwnersTexture = 0;
            }

            if (_parcelOwnersProgram != 0)
            {
                api.DeleteProgram(_parcelOwnersProgram);
                _parcelOwnersProgram = 0;
            }

            _parcelOwnersOverlayRevision = -1;
            _parcelOwnersTerrainBatches = 0;
        }
    }
}

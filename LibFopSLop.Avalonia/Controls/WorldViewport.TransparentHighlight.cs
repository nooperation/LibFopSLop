using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// View &gt; Highlight Transparent (official Ctrl+Alt+T, LLDrawPoolAlpha::sShowDebugAlpha):
    /// paints alpha-blended faces red and invisiprim/water-exclusion faces green so transparent and
    /// invisible geometry can be seen and selected. The official draws the smoke texture through
    /// gHighlightProgram; this pass reuses the selection shader with a flat tint over the same static
    /// and flexible batches (avatars are GPU-skinned and are not replayed here).
    /// </summary>
    public sealed partial class WorldViewport
    {
        /// <summary>Highlight Transparent: red alpha faces, green invisiprims.</summary>
        public static readonly StyledProperty<bool> HighlightTransparentProperty =
            AvaloniaProperty.Register<WorldViewport, bool>(nameof(HighlightTransparent));

        private static readonly Vector4 TransparentHighlightColor = new(1f, 0f, 0f, 0.5f);
        private static readonly Vector4 InvisibleHighlightColor = new(0f, 1f, 0f, 0.5f);
        private int _transparentHighlightBatches;

        public bool HighlightTransparent
        {
            get => GetValue(HighlightTransparentProperty);
            set => SetValue(HighlightTransparentProperty, value);
        }

        internal int TransparentHighlightBatchCount => _transparentHighlightBatches;

        private void DrawTransparentHighlight(
            OpenGlApi api,
            Matrix4x4 viewProjection,
            WorldFrustum? frustum,
            Vector3 eye,
            float drawDistance,
            float focalPixels,
            float minimumPixelRadius)
        {
            if (HighlightTransparent == false || _selectionProgram == 0)
            {
                _transparentHighlightBatches = 0;
                return;
            }

            var batches = 0;
            api.UseProgram(_selectionProgram);
            api.UniformMatrix4fv(_selectionViewProjectionLocation, 1, false, MatrixToOpenGlColumnMajor(viewProjection));
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(Matrix4x4.Identity));
            api.Uniform1f(_selectionThicknessLocation, 0f);
            api.Uniform1f(_selectionShellScaleLocation, 0f);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(false);
            api.Enable(OpenGlApi.Blend);
            api.BlendFunc(OpenGlApi.SourceAlpha, OpenGlApi.OneMinusSourceAlpha);
            SetCullFace(api, false);

            if (_staticMeshUsesCells == true)
            {
                foreach (var cell in _gpuStaticCells)
                {
                    if (frustum is not null
                        && frustum.IntersectsSphere(cell.Layout.Center, cell.Layout.BoundsRadius) == false)
                    {
                        continue;
                    }

                    api.BindVertexArray(cell.VertexArray);
                    foreach (var batch in cell.Batches)
                    {
                        if (DrawTransparentHighlightBatch(
                                api,
                                batch,
                                Matrix4x4.Identity,
                                eye,
                                drawDistance,
                                focalPixels,
                                minimumPixelRadius))
                        {
                            batches++;
                        }
                    }
                }
            }
            else if (_activeMesh is { } mesh)
            {
                api.BindVertexArray(_vertexArray);
                foreach (var batch in mesh.Batches)
                {
                    if (DrawTransparentHighlightBatch(
                            api,
                            batch,
                            Matrix4x4.Identity,
                            eye,
                            drawDistance,
                            focalPixels,
                            minimumPixelRadius))
                    {
                        batches++;
                    }
                }
            }

            if (_activeFlexibleMesh is { } flexible)
            {
                api.BindVertexArray(_flexibleVertexArray);
                foreach (var batch in flexible.Batches)
                {
                    if (DrawTransparentHighlightBatch(
                            api,
                            batch,
                            GetModelTransform(batch),
                            eye,
                            drawDistance,
                            focalPixels,
                            minimumPixelRadius))
                    {
                        batches++;
                    }
                }
            }

            _transparentHighlightBatches = batches;
            api.Disable(OpenGlApi.Blend);
            api.Enable(OpenGlApi.DepthTest);
            api.DepthFunc(OpenGlApi.LessOrEqual);
            api.DepthMask(true);
            SetCullFace(api, true);
            api.UseProgram(_program);
            api.BindVertexArray(_vertexArray);
        }

        private bool DrawTransparentHighlightBatch(
            OpenGlApi api,
            WorldDrawBatch batch,
            Matrix4x4 model,
            Vector3 eye,
            float drawDistance,
            float focalPixels,
            float minimumPixelRadius)
        {
            var invisible = batch.Material.WaterExclusion;
            if (invisible == false && batch.Material.AlphaMode != WorldAlphaMode.Blend)
            {
                return false;
            }

            if (batch.Material.IsWater || batch.IndexCount <= 0)
            {
                return false;
            }

            var center = model == Matrix4x4.Identity
                ? batch.SortCenter
                : Vector3.Transform(batch.SortCenter, model);
            var distance = Vector3.Distance(center, eye);
            if (distance - batch.BoundingRadius > drawDistance
                || batch.BoundingRadius * focalPixels / MathF.Max(distance, 0.001f) < minimumPixelRadius)
            {
                return false;
            }

            var color = invisible ? InvisibleHighlightColor : TransparentHighlightColor;
            api.UniformMatrix4fv(_selectionModelLocation, 1, false, MatrixToOpenGlColumnMajor(model));
            api.Uniform4f(_selectionColorLocation, color.X, color.Y, color.Z, color.W);
            api.DrawElements(
                OpenGlApi.Triangles,
                batch.IndexCount,
                OpenGlApi.UnsignedInt,
                new IntPtr(batch.StartIndex * sizeof(uint)));
            return true;
        }
    }
}

using System.Numerics;
using System.Runtime.CompilerServices;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The control avatar's position and scale limits (LLControlAvatar::getNewConstraintFixups,
    /// llcontrolavatar.cpp:100-155). The animated extents are the pelvis padded by 0.25 m, stretched by every rigged
    /// joint's box moved by that joint's skinning matrix (LLVOAvatar::calculateSpatialExtents with box detail 3,
    /// llvoavatar.cpp:1413-1580). When the box drifts more than <see cref="MaxLegalOffset"/> from a region object's
    /// position the skeleton is pulled back; a box larger than <see cref="MaxLegalSize"/> is scaled down. Worn objects
    /// get only the scale limit.
    /// </summary>
    public static class AnimeshConstraints
    {
        /// <summary>AnimatedObjectsMaxLegalOffset (LLControlAvatar::MAX_LEGAL_OFFSET).</summary>
        public const float MaxLegalOffset = 3f;

        /// <summary>AnimatedObjectsMaxLegalSize (LLControlAvatar::MAX_LEGAL_SIZE).</summary>
        public const float MaxLegalSize = 64f;

        private const float StartPadding = 0.25f;

        // Per skin-joint boxes of the bind-shaped vertices weighted to that joint (LLJointRiggingInfo's rigged
        // extents), computed once per decoded mesh.
        private static readonly ConditionalWeakTable<WorldObjectMesh, JointBoxes> s_boxes = new();

        private sealed class JointBoxes(Vector3[] min, Vector3[] max)
        {
            public Vector3[] Min { get; } = min;
            public Vector3[] Max { get; } = max;
        }

        /// <summary>Starts an extents box at the pelvis (in the same space the palettes skin into), padded.</summary>
        public static void Begin(Vector3 pelvis, Matrix4x4 toFrame, out Vector3 min, out Vector3 max)
        {
            var start = Vector3.Transform(pelvis, toFrame);
            min = start - new Vector3(StartPadding);
            max = start + new Vector3(StartPadding);
        }

        /// <summary>Stretches the box by one rigged mesh's joint boxes, each moved by its palette entry then <paramref name="toFrame"/>.</summary>
        public static void Accumulate(WorldObjectMesh mesh, Matrix4x4[] palette, Matrix4x4 toFrame, ref Vector3 min, ref Vector3 max)
        {
            if (mesh.Skin is null || mesh.SkinWeights is null || palette.Length == 0)
            {
                return;
            }

            var boxes = s_boxes.GetValue(mesh, Build);
            var count = Math.Min(boxes.Min.Length, palette.Length);
            for (var joint = 0; joint < count; joint++)
            {
                var low = boxes.Min[joint];
                var high = boxes.Max[joint];
                if (low.X > high.X)
                {
                    continue;
                }

                var matrix = palette[joint] * toFrame;
                for (var corner = 0; corner < 8; corner++)
                {
                    var point = Vector3.Transform(
                        new Vector3((corner & 1) == 0 ? low.X : high.X, (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z),
                        matrix);
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                }
            }
        }

        /// <summary>
        /// The fixups for unscaled extents measured relative to the object's position (the frame origin).
        /// <paramref name="positionLimited"/> is false for worn objects. The translation is in the frame's axes and
        /// applies after the scale.
        /// </summary>
        public static (Vector3 Translation, float Scale) Compute(Vector3 min, Vector3 max, bool positionLimited)
        {
            if (IsValidBox(min, max) == false)
            {
                return (Vector3.Zero, 1f);
            }

            var dimensions = max - min;
            var boxSize = MathF.Max(dimensions.X, MathF.Max(dimensions.Y, dimensions.Z));
            var scale = boxSize > MaxLegalSize ? MaxLegalSize / boxSize : 1f;
            var translation = Vector3.Zero;
            if (positionLimited)
            {
                // point_to_box_offset(vol_pos, extents): from the object's position to the nearest point of the box
                // the skeleton is drawn with (scaled about the frame origin, where the control avatar's root sits).
                var offset = Vector3.Clamp(Vector3.Zero, min * scale, max * scale);
                var distance = offset.Length();
                if (distance > MaxLegalOffset)
                {
                    translation = -((distance - MaxLegalOffset) / distance) * offset;
                }
            }

            return (translation, scale);
        }

        /// <summary>The matrix to append to every palette entry: the scale about the root, then the translation.</summary>
        public static Matrix4x4 ToPaletteMatrix(Vector3 translation, float scale)
        {
            return scale == 1f && translation == Vector3.Zero
                ? Matrix4x4.Identity
                : Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(translation);
        }

        private static bool IsValidBox(Vector3 min, Vector3 max)
        {
            // box_valid_and_non_zero (llcontrolavatar.cpp): finite, ordered and not empty.
            var size = max - min;
            return float.IsFinite(min.X + min.Y + min.Z + max.X + max.Y + max.Z)
                && size.X >= 0 && size.Y >= 0 && size.Z >= 0
                && size.LengthSquared() > 0;
        }

        private static JointBoxes Build(WorldObjectMesh mesh)
        {
            var skin = mesh.Skin!;
            var weights = mesh.SkinWeights!;
            var jointCount = Math.Min(skin.JointNames.Length, 255);
            var min = new Vector3[jointCount];
            var max = new Vector3[jointCount];
            Array.Fill(min, new Vector3(float.PositiveInfinity));
            Array.Fill(max, new Vector3(float.NegativeInfinity));
            if (weights.JointIndices.Length != mesh.Positions.Length * 4 || weights.Weights.Length != mesh.Positions.Length || jointCount == 0)
            {
                return new JointBoxes(min, max);
            }

            for (var index = 0; index < mesh.Positions.Length; index++)
            {
                var position = Vector3.Transform(mesh.Positions[index], skin.BindShapeMatrix);
                var vertexWeights = weights.Weights[index];
                for (var influence = 0; influence < 4; influence++)
                {
                    if (vertexWeights[influence] <= 0f)
                    {
                        continue;
                    }

                    // Same clamp as the skinning loop (llskinningutil.cpp).
                    var joint = Math.Min(weights.JointIndices[(index * 4) + influence], jointCount - 1);
                    min[joint] = Vector3.Min(min[joint], position);
                    max[joint] = Vector3.Max(max[joint], position);
                }
            }

            return new JointBoxes(min, max);
        }
    }
}

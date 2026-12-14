using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Conversions between the wire quanta in <see cref="ObjectShapeParameters"/> and the viewer's
    /// displayed shape values. The quanta come from LLVolumeParams (llvolume.h: CUT_QUANTA and
    /// HOLLOW_QUANTA = 0.00002, SCALE/SHEAR/TAPER = 0.01, REV_QUANTA = 0.015) and the packing in
    /// LLVolumeMessage::packPathParams/unpackPathParams (the cut/profile end values are stored
    /// inverted as 50000 - value/0.00002, and path scale is stored as 200 - value/0.01).
    /// </summary>
    public static class ObjectShapeParameterConversion
    {
        public const float CutQuanta = 0.00002f;
        public const float ScaleQuanta = 0.01f;
        public const float TaperQuanta = 0.01f;
        public const float ShearQuanta = 0.01f;
        public const float RevolutionQuanta = 0.015f;

        public static float CutBegin(ObjectShapeParameters shape)
        {
            return shape.PathBegin * CutQuanta;
        }

        public static ushort WireCutBegin(float value)
        {
            return (ushort)Math.Round(Math.Clamp(value, 0f, 0.98f) / CutQuanta);
        }

        public static float CutEnd(ObjectShapeParameters shape)
        {
            return (50000 - shape.PathEnd) * CutQuanta;
        }

        public static ushort WireCutEnd(float value)
        {
            return (ushort)(50000 - Math.Round(Math.Clamp(value, 0.02f, 1f) / CutQuanta));
        }

        public static float SliceBegin(ObjectShapeParameters shape)
        {
            return shape.ProfileBegin * CutQuanta;
        }

        public static ushort WireSliceBegin(float value)
        {
            return (ushort)Math.Round(Math.Clamp(value, 0f, 0.98f) / CutQuanta);
        }

        public static float SliceEnd(ObjectShapeParameters shape)
        {
            return (50000 - shape.ProfileEnd) * CutQuanta;
        }

        public static ushort WireSliceEnd(float value)
        {
            return (ushort)(50000 - Math.Round(Math.Clamp(value, 0.02f, 1f) / CutQuanta));
        }

        public static float Hollow(ObjectShapeParameters shape)
        {
            return shape.ProfileHollow * CutQuanta;
        }

        public static ushort WireHollow(float value)
        {
            return (ushort)Math.Round(Math.Clamp(value, 0f, 1f) / CutQuanta);
        }

        public static float HoleSizeX(ObjectShapeParameters shape)
        {
            return (200 - shape.PathScaleX) * ScaleQuanta;
        }

        public static byte WireHoleSizeX(float value)
        {
            return (byte)(200 - Math.Round(Math.Clamp(value, 0f, 2f) / ScaleQuanta));
        }

        public static float HoleSizeY(ObjectShapeParameters shape)
        {
            return (200 - shape.PathScaleY) * ScaleQuanta;
        }

        public static byte WireHoleSizeY(float value)
        {
            return (byte)(200 - Math.Round(Math.Clamp(value, 0f, 2f) / ScaleQuanta));
        }

        /// <summary>
        /// Boxes, cylinders and prisms use the path scale as top size, which the official floater
        /// shows as 1 - scale (llpanelobject.cpp); spheres show it as a dimple and the round path
        /// shapes show it as hole size, both direct.
        /// </summary>
        public static bool ScaleIsTopSize(PrimitiveKind? kind)
        {
            return kind is PrimitiveKind.Cube or PrimitiveKind.Cylinder or PrimitiveKind.Prism;
        }

        public static float DisplayScaleX(ObjectShapeParameters shape, PrimitiveKind? kind)
        {
            var scale = HoleSizeX(shape);
            return ScaleIsTopSize(kind) ? 1f - scale : scale;
        }

        public static float DisplayScaleY(ObjectShapeParameters shape, PrimitiveKind? kind)
        {
            var scale = HoleSizeY(shape);
            return ScaleIsTopSize(kind) ? 1f - scale : scale;
        }

        public static byte WireDisplayScaleX(float displayed, PrimitiveKind? kind)
        {
            return WireHoleSizeX(ScaleIsTopSize(kind) ? 1f - displayed : displayed);
        }

        public static byte WireDisplayScaleY(float displayed, PrimitiveKind? kind)
        {
            return WireHoleSizeY(ScaleIsTopSize(kind) ? 1f - displayed : displayed);
        }

        public static float ShearX(ObjectShapeParameters shape)
        {
            return unchecked((sbyte)shape.PathShearX) * ShearQuanta;
        }

        public static byte WireShearX(float value)
        {
            return (byte)(sbyte)Math.Round(Math.Clamp(value, -0.5f, 0.5f) / ShearQuanta);
        }

        public static float ShearY(ObjectShapeParameters shape)
        {
            return unchecked((sbyte)shape.PathShearY) * ShearQuanta;
        }

        public static byte WireShearY(float value)
        {
            return (byte)(sbyte)Math.Round(Math.Clamp(value, -0.5f, 0.5f) / ShearQuanta);
        }

        /// <summary>
        /// LLPathParams stores twist as a fraction of the shape's maximum: linear (and flexible)
        /// paths use 180 degrees, circular paths use 360. llpanelobject.cpp converts with
        /// OBJECT_TWIST_LINEAR_MAX / OBJECT_TWIST_MAX on both sides.
        /// </summary>
        public static float TwistMaxDegrees(ObjectShapeParameters shape)
        {
            return shape.PathCurve is 0x10 or 0x80 ? 180f : 360f;
        }

        public static float TwistBeginDegrees(ObjectShapeParameters shape)
        {
            return shape.PathTwistBegin * ScaleQuanta * TwistMaxDegrees(shape);
        }

        public static sbyte WireTwistBegin(float degrees, float maxDegrees)
        {
            return (sbyte)Math.Clamp(
                Math.Round(degrees / maxDegrees / ScaleQuanta),
                sbyte.MinValue,
                sbyte.MaxValue);
        }

        public static float TwistDegrees(ObjectShapeParameters shape)
        {
            return shape.PathTwist * ScaleQuanta * TwistMaxDegrees(shape);
        }

        public static sbyte WireTwist(float degrees, float maxDegrees)
        {
            return (sbyte)Math.Clamp(
                Math.Round(degrees / maxDegrees / ScaleQuanta),
                sbyte.MinValue,
                sbyte.MaxValue);
        }

        public static float TaperX(ObjectShapeParameters shape)
        {
            return shape.PathTaperX * TaperQuanta;
        }

        public static sbyte WireTaperX(float value)
        {
            return (sbyte)Math.Clamp(Math.Round(value / TaperQuanta), sbyte.MinValue, sbyte.MaxValue);
        }

        public static float TaperY(ObjectShapeParameters shape)
        {
            return shape.PathTaperY * TaperQuanta;
        }

        public static sbyte WireTaperY(float value)
        {
            return (sbyte)Math.Clamp(Math.Round(value / TaperQuanta), sbyte.MinValue, sbyte.MaxValue);
        }

        public static float RadiusOffset(ObjectShapeParameters shape)
        {
            return shape.PathRadiusOffset * ScaleQuanta;
        }

        public static sbyte WireRadiusOffset(float value)
        {
            return (sbyte)Math.Clamp(Math.Round(value / ScaleQuanta), sbyte.MinValue, sbyte.MaxValue);
        }

        public static float Skew(ObjectShapeParameters shape)
        {
            return shape.PathSkew * ScaleQuanta;
        }

        public static sbyte WireSkew(float value)
        {
            return (sbyte)Math.Clamp(Math.Round(value / ScaleQuanta), sbyte.MinValue, sbyte.MaxValue);
        }

        public static float Revolutions(ObjectShapeParameters shape)
        {
            return shape.PathRevolutions * RevolutionQuanta + 1f;
        }

        public static byte WireRevolutions(float value)
        {
            return (byte)Math.Clamp(
                Math.Round((Math.Clamp(value, 1f, 4.465f) - 1f) / RevolutionQuanta),
                0,
                byte.MaxValue);
        }

        /// <summary>Hole shape from the ProfileCurve high nibble: 0 same, 1 circle, 2 square, 3 triangle.</summary>
        public static int HoleShape(ObjectShapeParameters shape)
        {
            return (shape.ProfileCurve >> 4) & 0x03;
        }

        public static ObjectShapeParameters WithHoleShape(ObjectShapeParameters shape, int holeShape)
        {
            return shape with
            {
                ProfileCurve = (byte)((shape.ProfileCurve & 0x0F) | ((holeShape & 0x03) << 4)),
            };
        }
    }
}

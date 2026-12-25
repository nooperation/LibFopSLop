using System.Numerics;

namespace LibFopSLop.Client.Blueprints
{
    /// <summary>An upright box around an object in region metres.</summary>
    public readonly record struct UprightBox(Vector3 Low, Vector3 High)
    {
        public Vector3 Size => High - Low;

        public UprightBox Union(UprightBox other) => new(Vector3.Min(Low, other.Low), Vector3.Max(High, other.High));

        /// <summary>Around a turned prim: each axis reaches as far as the three half sizes do along it.</summary>
        public static UprightBox Around(Vector3 centre, Quaternion rotation, Vector3 size)
        {
            var half = size / 2;
            var reach = Vector3.Abs(Vector3.Transform(Vector3.UnitX * half.X, rotation))
                + Vector3.Abs(Vector3.Transform(Vector3.UnitY * half.Y, rotation))
                + Vector3.Abs(Vector3.Transform(Vector3.UnitZ * half.Z, rotation));
            return new UprightBox(centre - reach, centre + reach);
        }
    }
}

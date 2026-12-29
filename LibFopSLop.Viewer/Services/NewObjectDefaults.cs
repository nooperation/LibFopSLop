using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How an object made with Build starts out. As it comes, that is the official half metre of plywood.</summary>
    public sealed class NewObjectDefaults
    {
        public const double SmallestSide = 0.01;
        public const double LargestSide = 64;
        private const double UsualSide = 0.5;

        public double SizeX { get; set; } = UsualSide;

        public double SizeY { get; set; } = UsualSide;

        public double SizeZ { get; set; } = UsualSide;

        public ObjectMaterial Material { get; set; } = ObjectMaterial.Wood;

        /// <summary>The blank white texture in place of plywood.</summary>
        public bool IsBlank { get; set; }

        public bool IsPhysical { get; set; }

        public bool IsTemporary { get; set; }

        public bool IsPhantom { get; set; }

        /// <summary>The order of the list in the window; "Light" is no longer given to new objects.</summary>
        public static IReadOnlyList<string> MaterialNames { get; } = ["Stone", "Metal", "Glass", "Wood", "Flesh", "Plastic", "Rubber"];

        [System.Text.Json.Serialization.JsonIgnore]
        public int MaterialIndex
        {
            get => (int)Material;
            set
            {
                if (value >= 0 && value < MaterialNames.Count)
                {
                    Material = (ObjectMaterial)value;
                }
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public Vector3 Size => new((float)SizeX, (float)SizeY, (float)SizeZ);

        /// <summary>The flags to set after the object is there, or null when it needs none.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public ObjectBehavior? Behavior => IsPhysical || IsTemporary || IsPhantom
            ? new ObjectBehavior(IsPhysical ? true : null, IsTemporary ? true : null, IsPhantom ? true : null)
            : null;

        /// <summary>The same with sizes and a material the grid takes.</summary>
        public NewObjectDefaults Checked()
        {
            SizeX = Side(SizeX);
            SizeY = Side(SizeY);
            SizeZ = Side(SizeZ);
            if ((int)Material >= MaterialNames.Count)
            {
                Material = ObjectMaterial.Wood;
            }

            return this;

            static double Side(double value) => double.IsFinite(value) ? Math.Clamp(value, SmallestSide, LargestSide) : UsualSide;
        }
    }
}

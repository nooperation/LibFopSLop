using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

namespace LibFopSLop.Client.Models
{
    /// <summary>The joints a rigged mesh may use: bones and collision volumes of avatar_skeleton.xml, with their other names.</summary>
    internal sealed class ModelSkeleton
    {
        private static readonly Lazy<ModelSkeleton> s_default = new(Load);

        private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
        private readonly List<Joint> _joints = [];

        public static ModelSkeleton Default => s_default.Value;

        public Joint this[int index] => _joints[index];

        public int Count => _joints.Count;

        /// <summary>-1 for a name the skeleton does not know. Exporters write spaces as underscores.</summary>
        public int IndexOf(string name)
        {
            return _byName.TryGetValue(name, out var index) || _byName.TryGetValue(name.Replace(' ', '_'), out index) ? index : -1;
        }

        private static ModelSkeleton Load()
        {
            using var stream = typeof(ModelSkeleton).Assembly.GetManifestResourceStream("LibFopSLop.Client.Models.avatar_skeleton.xml")
                ?? throw new InvalidOperationException("The avatar skeleton is missing from the library.");
            var result = new ModelSkeleton();
            foreach (var bone in XDocument.Load(stream).Root!.Elements("bone"))
            {
                result.Add(bone, -1);
            }

            return result;
        }

        private void Add(XElement element, int parent)
        {
            var name = element.Attribute("name")!.Value;
            var index = _joints.Count;
            var isVolume = element.Name.LocalName == "collision_volume";
            _joints.Add(new Joint(name, parent, isVolume, Vector("pos"), Vector("rot"), Vector("scale")));
            _byName[name] = index;
            foreach (var alias in (element.Attribute("aliases")?.Value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                _byName.TryAdd(alias, index);
            }

            foreach (var child in element.Elements())
            {
                Add(child, index);
            }

            Vector3 Vector(string attribute)
            {
                var parts = element.Attribute(attribute)!.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new Vector3(Number(parts[0]), Number(parts[1]), Number(parts[2]));
            }

            static float Number(string text)
            {
                return float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        /// <summary><paramref name="Position"/> is seen from the parent, <paramref name="Rotation"/> is in degrees about x, then y, then z.</summary>
        public sealed record Joint(string Name, int Parent, bool IsVolume, Vector3 Position, Vector3 Rotation, Vector3 Scale)
        {
            /// <summary>The joint at rest in an avatar that has it at <paramref name="place"/>. Only volumes are turned or sized.</summary>
            public Matrix4x4 At(Vector3 place)
            {
                var turn = Rotation * (MathF.PI / 180);
                return Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateRotationX(turn.X) * Matrix4x4.CreateRotationY(turn.Y)
                    * Matrix4x4.CreateRotationZ(turn.Z) * Matrix4x4.CreateTranslation(place);
            }
        }
    }
}

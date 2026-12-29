using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Where worn HUDs go when they are drawn at another size. HUDs of one attachment point are moved together, so that
    /// those that were set side by side still are. The one closest to an edge decides: close to an edge its distance to
    /// it scales with its size, so that it neither leaves the screen nor comes away from the edge; in the middle it stays.
    /// Places are those of the root prims, right and up from the middle, in viewport heights. The size of a HUD plays
    /// no part, because one that opens and closes a panel would move.
    /// </summary>
    public sealed class WorldHudPlacement
    {
        /// <summary>How far from an edge a HUD counts as placed at that edge, in viewport heights.</summary>
        private const float EdgeZone = 0.2f;

        private readonly Dictionary<byte, Vector2> _references = [];
        private readonly float _aspect;

        public WorldHudPlacement(float aspect, float size)
        {
            _aspect = aspect;
            Size = size;
        }

        public float Size { get; }

        /// <summary>The place of a root whose offset from its attachment point is <paramref name="offset"/> in HUD space.</summary>
        public static Vector2 PlaceOf(byte attachmentPoint, Vector3 offset, float aspect)
        {
            var point = WorldHudLayout.GetPointPosition(attachmentPoint);
            return new Vector2(-((aspect * point.Y) + offset.Y), point.Z + offset.Z);
        }

        public void Add(byte attachmentPoint, Vector2 place)
        {
            if (_references.TryGetValue(attachmentPoint, out var reference))
            {
                place = new Vector2(
                    MathF.Abs(place.X) > MathF.Abs(reference.X) ? place.X : reference.X,
                    MathF.Abs(place.Y) > MathF.Abs(reference.Y) ? place.Y : reference.Y);
            }

            _references[attachmentPoint] = place;
        }

        public Vector2 Place(byte attachmentPoint, Vector2 place)
        {
            var reference = _references.GetValueOrDefault(attachmentPoint, place);
            return new Vector2(Place(reference.X, _aspect / 2f), Place(reference.Y, 0.5f)) + ((place - reference) * Size);
        }

        private float Place(float position, float half)
        {
            var near = MathF.Min(EdgeZone, half / 2f);
            var distance = half - MathF.Abs(position);
            // Beyond the zone the rest of the way to the middle takes up the difference
            var placed = distance <= near
                ? distance * Size
                : (near * Size) + ((distance - near) * (half - (near * Size)) / (half - near));
            return MathF.CopySign(half - placed, position);
        }
    }
}

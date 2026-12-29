using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What the Nearby map shows on top of a region's tile: its large objects and yours
    /// (LLViewerObjectList::renderObjectsForMap, llviewerobjectlist.cpp:1721-1804) and the borders of its parcels
    /// (LLViewerParcelOverlay::renderPropertyLinesOnMinimap).
    /// </summary>
    public static class LocalMapLayer
    {
        /// <summary>One pixel is one metre.</summary>
        public const int Size = 256;

        private const byte Primitive = 9;
        // Smaller things are only shown when they are yours (llviewerobject.cpp:3999-4019)
        private const float SmallestShown = 7.5f;
        private const float SmallestOwnRadius = 2f;
        private const byte WestLine = 0x40;
        private const byte SouthLine = 0x80;

        // NetMap colours (skins/default/colors.xml:618-633), as BGRA
        private const uint OtherAbove = 0xFF3D3D3D;
        private const uint OtherBelow = 0xFF1F1F1F;
        private const uint OwnAbove = 0xFF00D9D9;
        private const uint OwnBelow = 0xFF00A1A1;
        private const uint GroupAbove = 0xFFD900D9;
        private const uint GroupBelow = 0xFFA100A1;
        internal const uint Physical = 0xFFFF4040;
        internal const uint WithScript = 0xFFFF9A1F;

        /// <summary>A border from one corner of a 4 m cell to another, in cells from the south-west corner of the region.</summary>
        public readonly record struct Border(int FromX, int FromY, int ToX, int ToY);

        /// <summary>The objects of every region in <paramref name="waterHeights"/>, north at the top, transparent elsewhere.</summary>
        public static Dictionary<ulong, uint[]> Paint(
            IReadOnlyList<WorldObjectSnapshot> observed,
            IReadOnlyDictionary<ulong, float> waterHeights,
            bool marksPhysical = false,
            bool marksScripted = false)
        {
            var images = waterHeights.Keys.ToDictionary(handle => handle, _ => new uint[Size * Size]);
            // Only what a shown part can hang on: a region has many times more parts than roots
            var parents = new Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot>();
            foreach (var item in observed)
            {
                if (item.ParentLocalId == 0 && item.Pcode == Primitive && images.ContainsKey(item.RegionHandle))
                {
                    parents[(item.RegionHandle, item.LocalId)] = item;
                }
            }

            // Yours after those of others and what is marked last, so that nothing covers them
            for (var turn = 0; turn < 3; turn++)
            {
                foreach (var item in observed)
                {
                    var isOwn = item.Flags.HasFlag(ObjectFlags.OwnedByYou);
                    var isPhysical = marksPhysical && item.Flags.HasFlag(ObjectFlags.Physics);
                    var isMarked = isPhysical || (marksScripted && item.Flags.HasFlag(ObjectFlags.Scripted));
                    if (turn != (isMarked ? 2 : isOwn ? 1 : 0)
                        || item.Pcode != Primitive
                        || item.Scale is not { } scale
                        || (isOwn == false && isPhysical == false && scale.LengthSquared() <= SmallestShown * SmallestShown)
                        || images.TryGetValue(item.RegionHandle, out var image) == false
                        || FindPosition(item, parents) is not { } position)
                    {
                        continue;
                    }

                    // The factor is the official one
                    var radius = Math.Min((scale.X + scale.Y) * 0.25f * 1.3f, Size);
                    if (isOwn || isPhysical)
                    {
                        radius = Math.Max(radius, SmallestOwnRadius);
                    }

                    var isAbove = position.Z >= waterHeights[item.RegionHandle];
                    var color = isPhysical ? Physical : isMarked ? WithScript : (isOwn, item.Flags.HasFlag(ObjectFlags.GroupOwned)) switch
                    {
                        (false, _) => isAbove ? OtherAbove : OtherBelow,
                        (true, true) => isAbove ? GroupAbove : GroupBelow,
                        (true, false) => isAbove ? OwnAbove : OwnBelow,
                    };
                    FillSquare(image, position, radius, color);
                }
            }

            return images;
        }

        /// <summary>The parcel borders of a region, neighbouring pieces joined, its north and east edge included.</summary>
        public static List<Border> FindBorders(ReadOnlySpan<byte> cells)
        {
            const int Edge = ParcelOverlaySnapshot.CellsPerEdge;
            var borders = new List<Border>();
            for (var line = 0; line <= Edge; line++)
            {
                var westStart = -1;
                var southStart = -1;
                for (var along = 0; along <= Edge; along++)
                {
                    var isWest = along < Edge && (line == Edge || (cells[(along * Edge) + line] & WestLine) != 0);
                    var isSouth = along < Edge && (line == Edge || (cells[(line * Edge) + along] & SouthLine) != 0);
                    if (isWest && westStart < 0)
                    {
                        westStart = along;
                    }
                    else if (isWest == false && westStart >= 0)
                    {
                        borders.Add(new Border(line, westStart, line, along));
                        westStart = -1;
                    }

                    if (isSouth && southStart < 0)
                    {
                        southStart = along;
                    }
                    else if (isSouth == false && southStart >= 0)
                    {
                        borders.Add(new Border(southStart, line, along, line));
                        southStart = -1;
                    }
                }
            }

            return borders;
        }

        // Null for what is worn, and for a part whose root is not known yet
        private static Vector3? FindPosition(
            WorldObjectSnapshot item,
            Dictionary<(ulong Region, uint LocalId), WorldObjectSnapshot> parents)
        {
            if (item.ParentLocalId == 0)
            {
                return item.Position;
            }

            if (parents.TryGetValue((item.RegionHandle, item.ParentLocalId), out var root) == false)
            {
                return null;
            }

            return root.Position + Vector3.Transform(item.Position ?? Vector3.Zero, root.Rotation ?? Quaternion.Identity);
        }

        private static void FillSquare(uint[] image, Vector3 position, float radius, uint color)
        {
            var diameter = (int)MathF.Round(2 * radius);
            var left = (int)MathF.Round(position.X) - (diameter / 2);
            var top = Size - 1 - (int)MathF.Round(position.Y) - (diameter / 2);
            var firstX = Math.Clamp(left, 0, Size);
            var lastX = Math.Clamp(left + diameter, 0, Size);
            for (var y = Math.Max(top, 0); y < Math.Min(top + diameter, Size); y++)
            {
                image.AsSpan((y * Size) + firstX, lastX - firstX).Fill(color);
            }
        }
    }
}

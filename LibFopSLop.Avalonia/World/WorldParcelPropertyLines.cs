using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Ports LLViewerParcelOverlay::renderPropertyLines (newview/llviewerparceloverlay.cpp): thin
    /// terrain-following ribbons along parcel borders, coloured by ownership — green self, cyan group,
    /// red other, orange for-sale and purple auction (the official PropertyColor* values). The source
    /// flags come from the simulator's ParcelOverlay cells, one per 4 m square.
    /// </summary>
    public static class WorldParcelPropertyLines
    {
        public const int CellsPerEdge = 64;
        public const float CellSize = 4f;
        // llviewerparceloverlay.cpp: LINE_WIDTH 0.0625 m.
        public const float LineWidth = 0.0625f;

        private const byte ColorMask = 0x07;
        private const byte WestLine = 0x40;
        private const byte SouthLine = 0x80;

        // skins/default/colors.xml PropertyColorOwned/Group/Self/ForSale/Auction.
        public static readonly Vector4 OtherColor = new(1f, 0f, 0f, 0.4f);
        public static readonly Vector4 GroupColor = new(0f, 0.72f, 0.72f, 0.4f);
        public static readonly Vector4 SelfColor = new(0f, 1f, 0f, 0.4f);
        public static readonly Vector4 ForSaleColor = new(1f, 0.5f, 0f, 0.4f);
        public static readonly Vector4 AuctionColor = new(0.5f, 0f, 1f, 0.4f);

        /// <summary>Public land is transparent in both the property-line pass and the ownership tint.</summary>
        public static readonly Vector4 AvailableColor = Vector4.Zero;

        /// <summary>
        /// The official ownership colour for a raw ParcelOverlay cell byte: green self, cyan group,
        /// red other, orange for sale, purple auction, transparent public.
        /// </summary>
        public static Vector4 ColorForCell(byte cell)
        {
            return ColorFor(cell & ColorMask);
        }

        /// <summary>Triangles for one ownership colour; indices are contiguous in the shared buffer.</summary>
        public readonly record struct Group(Vector4 Color, int StartIndex, int IndexCount);

        /// <summary>Render-space positions (three floats per vertex) and colour-grouped triangle ranges.</summary>
        public sealed record Geometry(float[] Positions, uint[] Indices, IReadOnlyList<Group> Groups)
        {
            public static Geometry Empty { get; } = new([], [], []);

            public bool IsEmpty => Indices.Length == 0 || Positions.Length == 0;

            public int VertexCount => Positions.Length / 3;
        }

        /// <summary>
        /// Builds the boundary ribbons. <paramref name="heightAt"/> returns the region-local land height
        /// at a point (null when no terrain patch is loaded); points below the water plane are lifted to
        /// the surface as the official render pass does when the camera is above water.
        /// </summary>
        public static Geometry Build(
            ReadOnlySpan<byte> cells,
            Func<float, float, float?> heightAt,
            float waterHeight)
        {
            ArgumentNullException.ThrowIfNull(heightAt);
            if (cells.Length < CellsPerEdge * CellsPerEdge)
            {
                return Geometry.Empty;
            }

            var positions = new List<float>();
            var indicesByColor = new List<uint>[6];
            for (var color = 0; color < indicesByColor.Length; color++)
            {
                indicesByColor[color] = [];
            }

            var surface = waterHeight + 0.01f;
            for (var row = 0; row < CellsPerEdge; row++)
            {
                for (var column = 0; column < CellsPerEdge; column++)
                {
                    var overlay = cells[(row * CellsPerEdge) + column];
                    var colorIndex = overlay & ColorMask;
                    if (colorIndex is < 1 or > 5)
                    {
                        continue;
                    }

                    var left = column * CellSize;
                    var bottom = row * CellSize;
                    var right = left + CellSize;
                    var top = bottom + CellSize;
                    var indices = indicesByColor[colorIndex];

                    if ((overlay & WestLine) != 0)
                    {
                        AppendEdge(left, bottom, 0f, 1f, LineWidth, 0f, indices, positions, heightAt, surface);
                    }

                    if (column == CellsPerEdge - 1
                        || (cells[(row * CellsPerEdge) + column + 1] & WestLine) != 0)
                    {
                        AppendEdge(right, bottom, 0f, 1f, -LineWidth, 0f, indices, positions, heightAt, surface);
                    }

                    if ((overlay & SouthLine) != 0)
                    {
                        AppendEdge(left, bottom, 1f, 0f, 0f, LineWidth, indices, positions, heightAt, surface);
                    }

                    if (row == CellsPerEdge - 1
                        || (cells[((row + 1) * CellsPerEdge) + column] & SouthLine) != 0)
                    {
                        AppendEdge(left, top, 1f, 0f, 0f, -LineWidth, indices, positions, heightAt, surface);
                    }
                }
            }

            if (positions.Count == 0)
            {
                return Geometry.Empty;
            }

            var groups = new List<Group>(5);
            var combined = new List<uint>();
            for (var colorIndex = 1; colorIndex < indicesByColor.Length; colorIndex++)
            {
                var indices = indicesByColor[colorIndex];
                if (indices.Count == 0)
                {
                    continue;
                }

                groups.Add(new Group(ColorFor(colorIndex), combined.Count, indices.Count));
                combined.AddRange(indices);
            }

            return new Geometry(positions.ToArray(), combined.ToArray(), groups);
        }

        private static Vector4 ColorFor(int colorIndex)
        {
            return colorIndex switch
            {
                0 => AvailableColor,
                2 => GroupColor,
                3 => SelfColor,
                4 => ForSaleColor,
                5 => AuctionColor,
                _ => OtherColor,
            };
        }

        /// <summary>
        /// One 4 m boundary strip: samples every metre from the edge point along (dx,dy), offset by
        /// (tickX,tickY) into the owning cell. The official builder subdivides where terrain crosses the
        /// water plane; clamping every sampled point produces the same visible surface for our pass.
        /// </summary>
        private static void AppendEdge(
            float startX,
            float startY,
            float dx,
            float dy,
            float tickX,
            float tickY,
            List<uint> indices,
            List<float> positions,
            Func<float, float, float?> heightAt,
            float surface)
        {
            const int Samples = (int)CellSize;
            var firstVertex = positions.Count / 3;
            for (var sample = 0; sample <= Samples; sample++)
            {
                var x = startX + (dx * sample);
                var y = startY + (dy * sample);
                AppendVertex(x + tickX, y + tickY, positions, heightAt, surface);
                AppendVertex(x, y, positions, heightAt, surface);
            }

            for (var sample = 0; sample < Samples; sample++)
            {
                var inside = firstVertex + (sample * 2);
                var outside = inside + 1;
                indices.Add((uint)inside);
                indices.Add((uint)outside);
                indices.Add((uint)(inside + 2));
                indices.Add((uint)outside);
                indices.Add((uint)(outside + 2));
                indices.Add((uint)(inside + 2));
            }
        }

        private static void AppendVertex(
            float x,
            float y,
            List<float> positions,
            Func<float, float, float?> heightAt,
            float surface)
        {
            var height = MathF.Max(heightAt(x, y) ?? surface, surface);
            var render = SecondLifeCoordinates.ToRenderPosition(new Vector3(x, y, height));
            positions.Add(render.X);
            positions.Add(render.Y);
            positions.Add(render.Z);
        }
    }
}

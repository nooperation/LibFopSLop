using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// The way from a vertex's texture coordinates to the texel as one 2D map: u' = XX u + XY v + X, v' = YX u + YY v + Y.
    /// The same as the world shader's transformUv followed by the V flip of its texture reads.
    /// </summary>
    internal readonly record struct WorldTextureAffine(float XX, float XY, float YX, float YY, float X, float Y)
    {
        public bool IsFinite => float.IsFinite(XX) && float.IsFinite(XY) && float.IsFinite(YX) && float.IsFinite(YY) && float.IsFinite(X) && float.IsFinite(Y);

        public static WorldTextureAffine Of(WorldSurfaceMaterial material)
        {
            var transform = material.GetShaderTextureTransform();
            var scale = transform.Scale;
            float xx, xy, yx, yy;
            if (material.UsesCenteredTextureTransform)
            {
                var (sine, cosine) = MathF.SinCos(transform.Rotation);
                (xx, xy) = (cosine * scale.X, -sine * scale.X);
                (yx, yy) = (sine * scale.Y, cosine * scale.Y);
            }
            else
            {
                var (sine, cosine) = MathF.SinCos(-transform.Rotation);
                (xx, xy) = (scale.X * cosine, -scale.Y * sine);
                (yx, yy) = (scale.X * sine, scale.Y * cosine);
            }

            var (x, y) = (transform.Offset.X, transform.Offset.Y);
            if (material.FlipTextureInputV)
            {
                x += xy;
                y += yy;
                xy = -xy;
                yy = -yy;
            }

            if (material.FlipTextureV)
            {
                yx = -yx;
                yy = -yy;
                y = 1f - y;
            }

            return new WorldTextureAffine(xx, xy, yx, yy, x, y);
        }

        public Vector2 Apply(Vector2 coordinates)
        {
            return new Vector2((XX * coordinates.X) + (XY * coordinates.Y) + X, (YX * coordinates.X) + (YY * coordinates.Y) + Y);
        }
    }

    /// <summary>
    /// What the vertices of the static cells need to know of their material, for draws that join many materials: the memory
    /// of a texture in the format of <see cref="WorldSkinPalette"/> (three texels an entry). The first entries are a
    /// directory, one per static cell, that says where the cell's own entries begin; a vertex holds its cell and the number
    /// of its material in it (<see cref="Code"/>).
    /// </summary>
    internal sealed class WorldMaterialTable
    {
        /// <summary>A vertex of a face that is in no joined draw.</summary>
        public const uint NoCode = uint.MaxValue;
        public const int MaximumSlots = 0xFFFF;
        private const int FirstRows = 16;
        private const int MostRows = 1024;
        private readonly WorldRangeAllocator _entries;
        private bool[] _dirtyRows = new bool[FirstRows];

        public WorldMaterialTable()
        {
            _entries = new WorldRangeAllocator(FirstRows * WorldSkinPalette.MatricesPerRow);
            _entries.TryAllocate(WorldScene.StaticCellCount, out _);
            Data = new float[FirstRows * WorldSkinPalette.TexelsPerRow * 4];
        }

        public float[] Data { get; private set; }

        public int Rows => _dirtyRows.Length;

        /// <summary>Whether the texture lacks something.</summary>
        public bool IsDirty { get; private set; }

        public long Used => _entries.Used - WorldScene.StaticCellCount;

        public static uint Code(int cell, int slot)
        {
            return (uint)cell is < WorldScene.StaticCellCount && (uint)slot < MaximumSlots ? ((uint)cell << 16) | (uint)slot : NoCode;
        }

        public static int Cell(uint code) => (int)(code >> 16);

        public static int Slot(uint code) => (int)(code & 0xFFFF);

        /// <summary>Room for a cell's materials, or -1. The cell's directory entry points at it from now on.</summary>
        public int AddCell(int cell, int count)
        {
            long start;
            while (_entries.TryAllocate(count, out start) == false)
            {
                if (Rows >= MostRows)
                {
                    return -1;
                }

                var rows = Rows * 2;
                var data = Data;
                Array.Resize(ref data, rows * WorldSkinPalette.TexelsPerRow * 4);
                Data = data;
                // The texture is made anew at this size
                _dirtyRows = new bool[rows];
                Array.Fill(_dirtyRows, true);
                IsDirty = true;
                _entries.Grow(rows * (long)WorldSkinPalette.MatricesPerRow);
            }

            PointAt(cell, (int)start);
            return (int)start;
        }

        /// <summary>Makes the vertices of a cell number read the entries from <paramref name="start"/> on.</summary>
        public void PointAt(int cell, int start)
        {
            if (Data[Offset(cell)] != start)
            {
                Data[Offset(cell)] = start;
                _dirtyRows[cell / WorldSkinPalette.MatricesPerRow] = true;
                IsDirty = true;
            }
        }

        public void RemoveCell(int start, int count)
        {
            _entries.Free(start, count);
        }

        public void Write(int entry, in WorldTextureAffine coordinates, int layer, Vector4 color)
        {
            var values = Data.AsSpan(Offset(entry), WorldSkinPalette.FloatsPerMatrix);
            values[0] = coordinates.XX;
            values[1] = coordinates.XY;
            values[2] = coordinates.YX;
            values[3] = coordinates.YY;
            values[4] = coordinates.X;
            values[5] = coordinates.Y;
            values[6] = layer;
            values[7] = 0f;
            color.CopyTo(values[8..]);
            _dirtyRows[entry / WorldSkinPalette.MatricesPerRow] = true;
            IsDirty = true;
        }

        /// <summary>The next rows the texture does not have yet, from <paramref name="from"/> on; to be called until there are none.</summary>
        public bool TryTakeDirtyRows(int from, out int start, out int count)
        {
            start = from;
            while (start < Rows && _dirtyRows[start] == false)
            {
                start++;
            }

            count = 0;
            while (start + count < Rows && _dirtyRows[start + count])
            {
                _dirtyRows[start + count] = false;
                count++;
            }

            IsDirty = count > 0;
            return count > 0;
        }

        private static int Offset(int entry) => entry * WorldSkinPalette.FloatsPerMatrix;
    }
}

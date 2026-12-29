namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Builds the RGBA ownership image sampled by the terrain "Land Owners" pass
    /// (LLViewerParcelOverlay::updateOverlayTexture and LLDrawPoolTerrain::hilightParcelOwners).
    /// One texel per 4 m ParcelOverlay cell; public land is fully transparent.
    /// </summary>
    public static class WorldParcelOwnershipTexture
    {
        public const int Size = WorldParcelPropertyLines.CellsPerEdge;

        /// <summary>Row-major RGBA8 texels, row 0 at the region's south edge.</summary>
        public static byte[] Build(ReadOnlySpan<byte> cells)
        {
            if (cells.Length < Size * Size)
            {
                return new byte[Size * Size * 4];
            }

            var rgba = new byte[Size * Size * 4];
            for (var index = 0; index < Size * Size; index++)
            {
                var color = WorldParcelPropertyLines.ColorForCell(cells[index]);
                rgba[index * 4] = ToByte(color.X);
                rgba[index * 4 + 1] = ToByte(color.Y);
                rgba[index * 4 + 2] = ToByte(color.Z);
                rgba[index * 4 + 3] = ToByte(color.W);
            }

            return rgba;
        }

        private static byte ToByte(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }
    }
}

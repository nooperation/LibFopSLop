using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One boundary edge of a parcel-collision bitmap, in region-local metres. <c>Vertical</c> edges
    /// run south-to-north (the viewer's WEST_MASK); the others run west-to-east (SOUTH_MASK).
    /// </summary>
    public readonly record struct WorldParcelBanLineSegment(
        float X1,
        float Y1,
        float X2,
        float Y2,
        bool Vertical);

    /// <summary>
    /// The simulator's 64x64 blocked-cell bitmap from a collision parcel reply, placed in scene
    /// space. The official viewer XORs each blocked cell's south and west edges into a 65x65 segment
    /// grid (LLViewerParcelMgr::writeSegmentsFromBitmap, llviewerparcelmgr.cpp:361-394), so edges
    /// shared by two blocked cells cancel and only the boundary survives; renderCollisionSegments
    /// (llglsandbox.cpp:523-660) then draws a vertical striped wall on each surviving edge, 50 m tall
    /// or 5000 m when the agent is banned or the region blocks fly-over. The wall is visible for
    /// ten seconds after a collision under the default ShowBanLines mode.
    /// </summary>
    public sealed record WorldParcelBanLines(
        byte[] Bitmap,
        Vector3 SceneOrigin,
        bool Banned,
        bool UsePassList,
        long ReceivedTimestamp)
    {
        public const int GridEdge = 64;
        public const float GridStepMeters = 4f;
        public const float ParcelHeight = 50f;
        public const float BanHeight = 5000f;
        public const float VisibleSeconds = 10f;
        private const int SegmentStride = GridEdge + 1;

        /// <summary>The bit order of SimParcelProperties.Bitmap: LSB-first within each byte.</summary>
        public bool IsBlocked(int x, int y)
        {
            if (x < 0 || x >= GridEdge || y < 0 || y >= GridEdge)
            {
                return false;
            }

            var index = (y * GridEdge) + x;
            var byteIndex = index / 8;
            return byteIndex < Bitmap.Length && (Bitmap[byteIndex] & (1 << (index % 8))) != 0;
        }

        /// <summary>Boundary edges of the blocked cells, ported from writeSegmentsFromBitmap.</summary>
        public List<WorldParcelBanLineSegment> ExtractSegments()
        {
            // SOUTH_MASK = 1, WEST_MASK = 2 on the official 65x65 segment grid.
            Span<byte> segments = stackalloc byte[SegmentStride * SegmentStride];
            for (var y = 0; y < GridEdge; y++)
            {
                for (var x = 0; x < GridEdge; x++)
                {
                    if (IsBlocked(x, y) == false)
                    {
                        continue;
                    }

                    var index = x + (y * SegmentStride);
                    segments[index] ^= 1;
                    segments[index + SegmentStride] ^= 1;
                    segments[index] ^= 2;
                    segments[index + 1] ^= 2;
                }
            }

            var result = new List<WorldParcelBanLineSegment>();
            for (var y = 0; y < SegmentStride; y++)
            {
                for (var x = 0; x < SegmentStride; x++)
                {
                    var mask = segments[x + (y * SegmentStride)];
                    var originX = x * GridStepMeters;
                    var originY = y * GridStepMeters;
                    if ((mask & 1) != 0)
                    {
                        result.Add(new WorldParcelBanLineSegment(
                            originX,
                            originY,
                            originX + GridStepMeters,
                            originY,
                            Vertical: false));
                    }

                    if ((mask & 2) != 0)
                    {
                        result.Add(new WorldParcelBanLineSegment(
                            originX,
                            originY,
                            originX,
                            originY + GridStepMeters,
                            Vertical: true));
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Builds a test/inspection bitmap that blocks a rectangle of cells. Used by the diagnostics
        /// `banLines` action so the renderer can be exercised without a simulator that refuses entry.
        /// </summary>
        public static byte[] CreateBitmap(int cellX, int cellY, int cellWidth, int cellHeight)
        {
            var bitmap = new byte[(GridEdge * GridEdge) / 8];
            for (var y = Math.Max(0, cellY); y < Math.Min(GridEdge, cellY + cellHeight); y++)
            {
                for (var x = Math.Max(0, cellX); x < Math.Min(GridEdge, cellX + cellWidth); x++)
                {
                    var index = (y * GridEdge) + x;
                    bitmap[index / 8] |= (byte)(1 << (index % 8));
                }
            }

            return bitmap;
        }
    }
}

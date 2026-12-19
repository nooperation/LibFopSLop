using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>The official ShowBanLines setting (settings.xml: 0 hide, 1 on collision, 2 on proximity).</summary>
    public enum WorldBanLinesMode
    {
        Hide = 0,
        OnCollision = 1,
        OnProximity = 2,
    }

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
    /// or 5000 m when the agent is banned or the region blocks fly-over. How long it shows depends on the
    /// ShowBanLines mode (<see cref="WorldBanLinesMode"/>).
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
        /// <summary>PARCEL_BAN_LINES_DRAW_SECS_ON_COLLISION (llviewerparcelmgr.cpp:76).</summary>
        public const float VisibleSeconds = 10f;
        /// <summary>PARCEL_COLLISION_DRAW_SECS_ON_PROXIMITY (llviewerparcelmgr.cpp:77).</summary>
        public const float ProximityVisibleSeconds = 1f;
        private const int SegmentStride = GridEdge + 1;

        /// <summary>How long the walls draw after <see cref="ReceivedTimestamp"/> (renderParcelCollision's expiration).</summary>
        public float DurationSeconds { get; init; } = VisibleSeconds;

        public bool IsVisibleAt(long timestamp)
        {
            return ReceivedTimestamp != 0
                && System.Diagnostics.Stopwatch.GetElapsedTime(ReceivedTimestamp, timestamp).TotalSeconds <= DurationSeconds;
        }

        /// <summary>
        /// A collision ParcelProperties reply (sequence id banned / not on list / not in group). The segments always
        /// update (llviewerparcelmgr.cpp:1885-1900); only On proximity restarts the timer, for one second.
        /// Returns the walls to draw now.
        /// </summary>
        public static WorldParcelBanLines? OnCollisionReply(
            WorldBanLinesMode mode,
            WorldParcelBanLines? shown,
            WorldParcelBanLines incoming,
            long now)
        {
            switch (mode)
            {
                case WorldBanLinesMode.OnProximity:
                    return incoming with { ReceivedTimestamp = now, DurationSeconds = ProximityVisibleSeconds };
                case WorldBanLinesMode.OnCollision:
                    // Walls still on screen from an earlier alert pick up the new segments without a new timer.
                    return shown is not null && shown.IsVisibleAt(now)
                        ? incoming with { ReceivedTimestamp = shown.ReceivedTimestamp, DurationSeconds = shown.DurationSeconds }
                        : null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// The simulator refused entry: an AlertMessage containing "Cannot enter parcel" (process_alert_message,
        /// llviewermessage.cpp:5306-5313) or a RegionEntry/LandClaim/LandBuy AccessBlocked notification
        /// (attempt_standard_notification, llviewermessage.cpp:5100-5136). On collision shows the last collision
        /// segments for ten seconds; the other modes leave the current walls alone.
        /// </summary>
        public static WorldParcelBanLines? OnEntryRefused(
            WorldBanLinesMode mode,
            WorldParcelBanLines? shown,
            WorldParcelBanLines? latest,
            long now)
        {
            if (mode != WorldBanLinesMode.OnCollision || latest is null)
            {
                return shown;
            }

            return latest with { ReceivedTimestamp = now, DurationSeconds = VisibleSeconds };
        }

        /// <summary>The alert names and text that trigger <see cref="OnEntryRefused"/>.</summary>
        public static bool IsEntryRefusedAlert(string message, IEnumerable<string> notificationNames)
        {
            if (message.Contains("Cannot enter parcel", StringComparison.Ordinal))
            {
                return true;
            }

            foreach (var name in notificationNames)
            {
                if (name is "RegionEntryAccessBlocked" or "LandClaimAccessBlocked" or "LandBuyAccessBlocked")
                {
                    return true;
                }
            }

            return false;
        }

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

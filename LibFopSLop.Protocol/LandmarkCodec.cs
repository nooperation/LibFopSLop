using System.Globalization;
using System.Numerics;
using System.Text;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// A landmark asset. Version 1 stores a global grid position; version 2 stores a region UUID and
    /// a region-local position (LLLandmark::constructFromString).
    /// </summary>
    public sealed record LandmarkAsset(Guid RegionId, Vector3? LocalPosition, Vector3? GlobalPosition)
    {
        public bool IsRegionLocal => LocalPosition is not null;

        public override string ToString()
        {
            return nameof(LandmarkAsset);
        }
    }

    public static class LandmarkCodec
    {
        public const int MaximumAssetBytes = 65536;
        private static readonly UTF8Encoding s_utf8 = new(false, true);

        public static LandmarkAsset Decode(ReadOnlySpan<byte> asset)
        {
            if (asset.Length == 0 || asset.Length > MaximumAssetBytes)
            {
                throw new FormatException("LandmarkAssetLengthInvalid");
            }

            if (asset.StartsWith("﻿"u8))
            {
                asset = asset[3..];
            }

            var text = s_utf8.GetString(asset).TrimEnd('\0', '\r', '\n', ' ', '\t');
            var lines = text.Split('\n');
            if (lines.Length == 0)
            {
                throw new FormatException("LandmarkAssetHeaderMissing");
            }

            var header = lines[0].Trim();
            const string Prefix = "Landmark version ";
            if (header.StartsWith(Prefix, StringComparison.Ordinal) == false
                || int.TryParse(header.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var version) == false)
            {
                throw new FormatException("LandmarkAssetHeaderInvalid");
            }

            return version switch
            {
                1 => DecodeVersionOne(lines),
                2 => DecodeVersionTwo(lines),
                _ => throw new FormatException("LandmarkAssetVersionUnsupported"),
            };
        }

        private static LandmarkAsset DecodeVersionOne(string[] lines)
        {
            foreach (var raw in lines.AsSpan(1))
            {
                var line = raw.Trim();
                if (line.StartsWith("position ", StringComparison.Ordinal))
                {
                    var position = ParseVector(line["position ".Length..], "LandmarkAssetPositionInvalid");
                    return new LandmarkAsset(Guid.Empty, null, position);
                }
            }

            throw new FormatException("LandmarkAssetPositionMissing");
        }

        private static LandmarkAsset DecodeVersionTwo(string[] lines)
        {
            Guid? regionId = null;
            Vector3? local = null;
            foreach (var raw in lines.AsSpan(1))
            {
                var line = raw.Trim();
                if (line.StartsWith("region_id ", StringComparison.Ordinal))
                {
                    var value = line["region_id ".Length..].Trim();
                    if (Guid.TryParseExact(value, "D", out var parsed) == false)
                    {
                        throw new FormatException("LandmarkAssetRegionInvalid");
                    }

                    regionId = parsed;
                }
                else if (line.StartsWith("local_pos ", StringComparison.Ordinal))
                {
                    local = ParseVector(line["local_pos ".Length..], "LandmarkAssetPositionInvalid");
                }
            }

            if (regionId is not { } id || id == Guid.Empty)
            {
                throw new FormatException("LandmarkAssetRegionMissing");
            }

            if (local is not { } position)
            {
                throw new FormatException("LandmarkAssetPositionMissing");
            }

            if (float.IsFinite(position.X) == false
                || float.IsFinite(position.Y) == false
                || float.IsFinite(position.Z) == false)
            {
                throw new FormatException("LandmarkAssetPositionInvalid");
            }

            return new LandmarkAsset(id, position, null);
        }

        private static Vector3 ParseVector(string text, string errorCode)
        {
            var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 3
                || float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) == false
                || float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) == false
                || float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) == false
                || float.IsFinite(x) == false
                || float.IsFinite(y) == false
                || float.IsFinite(z) == false)
            {
                throw new FormatException(errorCode);
            }

            return new Vector3(x, y, z);
        }
    }
}

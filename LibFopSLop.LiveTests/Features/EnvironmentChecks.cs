using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class EnvironmentChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            var firstSettings = await first.Environment.GetRegionAsync(token);
            var secondSettings = await second.Environment.GetRegionAsync(token);
            if (DateTimeSummary(firstSettings) != DateTimeSummary(secondSettings))
            {
                throw new LiveCheckException("RegionEnvironmentIdentityMismatch");
            }

            if (firstSettings.Tracks.Count == 0 || firstSettings.FrameCount == 0)
            {
                throw new LiveCheckException("RegionEnvironmentHasNoDayCycle");
            }

            if (firstSettings.DayLength <= 0)
            {
                throw new LiveCheckException("RegionEnvironmentHasNoDayLength");
            }

            // LLSettingsDay::TRACK_WATER is 0 and TRACK_SKY is 1; a legacy region document still carries both frames.
            var orderedTracks = firstSettings.Tracks.Where(track => track.Keyframes.Count > 1).ToArray();
            foreach (var track in orderedTracks)
            {
                var positions = track.Keyframes.Select(frame => frame.Position).ToArray();
                for (var index = 1; index < positions.Length; index++)
                {
                    if (positions[index] <= positions[index - 1])
                    {
                        throw new LiveCheckException("TrackKeyframesAreNotOrdered");
                    }
                }

                if (positions[0] < 0 || positions[^1] > 1)
                {
                    throw new LiveCheckException("TrackKeyframeOutsideTheDay");
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "environment",
                code = "RegionEnvironmentRead",
                environmentVersion = firstSettings.EnvironmentVersion,
                isDefault = firstSettings.IsDefault,
                dayLength = firstSettings.DayLength,
                dayOffset = firstSettings.DayOffset,
                flags = firstSettings.Flags,
                name = firstSettings.Name,
                assetId = firstSettings.AssetId,
                dayAsset = firstSettings.DayAssetId,
                dayName = firstSettings.DayName,
                trackAltitudes = firstSettings.TrackAltitudes,
                tracks = firstSettings.Tracks.Select(track => track.Keyframes
                    .Select(frame => new { position = frame.Position, type = frame.Type, asset = frame.AssetId, key = frame.KeyName })
                    .ToArray()).ToArray(),
                peerMatched = secondSettings.DateTimeSummary() == firstSettings.DateTimeSummary(),
            }));

            if (firstSettings.ParcelId is { } parcelId && parcelId > 0)
            {
                var parcelSettings = await first.Environment.GetParcelAsync(parcelId, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "environment",
                    code = "ParcelEnvironmentRead",
                    parcelId,
                    trackCount = parcelSettings.Tracks.Count,
                    frameCount = parcelSettings.FrameCount,
                    isDefault = parcelSettings.IsDefault,
                    dayLength = parcelSettings.DayLength,
                }));
            }
        }

        private static object Describe(EnvironmentSettings settings)
        {
            return new
            {
                name = settings.Name,
                assetId = settings.AssetId,
                environmentVersion = settings.EnvironmentVersion,
                isDefault = settings.IsDefault,
                regionId = settings.RegionId,
                parcelId = settings.ParcelId,
                dayLength = settings.DayLength,
                dayOffset = settings.DayOffset,
                dayAsset = settings.DayAssetId,
                dayName = settings.DayName,
                flags = settings.Flags,
                trackAltitudes = settings.TrackAltitudes,
                trackCount = settings.Tracks.Count,
                frameCount = settings.FrameCount,
                tracks = settings.Tracks.Select(track => track.Keyframes
                    .Select(frame => new { position = frame.Position, type = frame.Type, asset = frame.AssetId, key = frame.KeyName })
                    .ToArray()).ToArray(),
            };
        }

        private static string DateTimeSummary(this EnvironmentSettings settings)
        {
            return $"{settings.EnvironmentVersion}|{settings.DayLength}|{settings.DayOffset}|{settings.FrameCount}|{settings.IsDefault}";
        }
    }
}

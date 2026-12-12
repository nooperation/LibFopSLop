using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Calls the legacy EnvironmentSettings fallback. Where the grid grants the capability the document must name
    /// the current region and carry water/sky/day-cycle payloads (llwlhandlers.cpp:75-145); where it is absent the
    /// client must publish the default-day fallback instead of throwing.
    /// </summary>
    internal static class EnvironmentLegacyChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var granted = client.Capabilities.GetGranted().Contains("EnvironmentSettings");
            using var fallbacks = client.Subscribe<LegacyEnvironmentFallbackEvent>();
            var legacy = await client.Environment.GetLegacyAsync(token);

            if (granted)
            {
                if (legacy is null)
                {
                    string? reason = null;
                    using var reasonDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try
                    {
                        reason = (await fallbacks.ReadAsync(reasonDeadline.Token)).Code;
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "environment-legacy",
                        code = "LegacyEnvironmentReadFallback",
                        reason,
                    }));
                    throw new LiveCheckException("LegacyEnvironmentReadFailed");
                }

                var regionId = client.Regions.Current?.RegionId ?? Guid.Empty;
                if (legacy.MatchesRegion == false || (regionId != Guid.Empty && legacy.RegionId != regionId))
                {
                    throw new LiveCheckException("LegacyEnvironmentRegionMismatch");
                }

                // The viewer indexes the legacy array as [region info, day cycle, sky presets, water]
                // (llenvironment.cpp:2321 -> llsettingsvo.cpp:1320: legacy[1] is iterated as the day-cycle
                // keyframe array, legacy[2] as the named sky preset map, legacy[3] as the water map).
                var dayCycle = legacy.Entries.Count > 1 ? legacy.Entries[1] : null;
                var sky = legacy.Entries.Count > 2 ? legacy.Entries[2] : null;
                var water = legacy.Entries.Count > 3 ? legacy.Entries[3] : null;
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "environment-legacy",
                    code = "LegacyEnvironmentRead",
                    regionId = legacy.RegionId,
                    matchesRegion = legacy.MatchesRegion,
                    entries = legacy.Entries.Count,
                    dayCycle = dayCycle?.GetType().Name ?? "null",
                    sky = sky?.GetType().Name ?? "null",
                    water = water?.GetType().Name ?? "null",
                    skyPresets = sky is LibFopSLop.Protocol.LlsdXml.Map skyMap ? skyMap.Entries.Count : 0,
                    dayCycleKeyframes = dayCycle is LibFopSLop.Protocol.LlsdXml.Array dayArray ? dayArray.Items.Count : 0,
                }));
                if (dayCycle is not LibFopSLop.Protocol.LlsdXml.Array
                    || sky is not LibFopSLop.Protocol.LlsdXml.Map
                    || water is not LibFopSLop.Protocol.LlsdXml.Map)
                {
                    throw new LiveCheckException("LegacyEnvironmentUnexpectedShape");
                }

                // Set LIBFOPSLOP_LEGACY_DUMP=1 to print the raw legacy payload (day cycle, the first named
                // sky preset and the water map) for implementing or debugging the legacy converter.
                if (Environment.GetEnvironmentVariable("LIBFOPSLOP_LEGACY_DUMP") == "1")
                {
                    var skyEntries = ((LibFopSLop.Protocol.LlsdXml.Map)sky).Entries;
                    var firstSky = skyEntries.Count > 0 ? skyEntries.First() : default;
                    Console.WriteLine("legacy day cycle: " + LibFopSLop.Protocol.LlsdXml.Write(dayCycle));
                    Console.WriteLine("legacy sky preset '" + firstSky.Key + "': " + LibFopSLop.Protocol.LlsdXml.Write(firstSky.Value));
                    Console.WriteLine("legacy water: " + LibFopSLop.Protocol.LlsdXml.Write(water));
                }

                return;
            }

            if (legacy is not null)
            {
                throw new LiveCheckException("LegacyEnvironmentUnexpectedDocument");
            }

            // Without the grant the client must publish the default-day fallback rather than throw.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await using var reader = fallbacks.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);
                if (await reader.MoveNextAsync() == false || reader.Current.Code != "EnvironmentSettingsNotGranted")
                {
                    throw new LiveCheckException("LegacyEnvironmentFallbackMissing");
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new LiveCheckException("LegacyEnvironmentFallbackMissing");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "environment-legacy",
                code = "LegacyEnvironmentFallbackNotGranted",
            }));
        }
    }
}

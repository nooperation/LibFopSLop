using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class RegionDiagnosticsChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var statsEvents = owner.Subscribe<SimStatsReceivedEvent>();
            using var timeEvents = owner.Subscribe<WorldTimeReceivedEvent>();
            var statsTask = WaitForAsync(statsEvents, token);
            var timeTask = WaitForAsync(timeEvents, token);
            var info = await owner.Diagnostics.GetRegionInfoAsync(token);
            if (info.SimName.Length == 0 || info.MaxAgents == 0)
            {
                throw new LiveCheckException("RegionInfoIncomplete");
            }

            var current = owner.Regions.Current;
            if (current is null
                || current.Name != info.SimName
                || current.Flags != (info.RegionFlagsExtended ?? info.RegionFlags)
                || current.SimAccess != info.SimAccess
                || current.WaterHeight != info.WaterHeight
                || current.BillableFactor != info.BillableFactor)
            {
                throw new LiveCheckException("RegionInfoStateNotApplied");
            }

            var peerInfo = await observer.Diagnostics.GetRegionInfoAsync(token);
            if (peerInfo.SimName != info.SimName || peerInfo.EstateId != info.EstateId)
            {
                throw new LiveCheckException("RegionInfoPeerMismatch");
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            SimStats? stats = null;
            SimWorldTime? time = null;
            try
            {
                stats = (await statsTask.WaitAsync(stop.Token)).Stats;
                time = (await timeTask.WaitAsync(stop.Token)).Time;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            if (stats is null || stats.Stats.Count == 0 || stats.ObjectCapacity == 0)
            {
                throw new LiveCheckException("SimStatsNotObserved");
            }

            if (time is null || time.SecPerDay == 0)
            {
                throw new LiveCheckException("WorldTimeNotObserved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-diagnostics",
                code = "RegionInfoStatsAndWorldTimeObserved",
                simName = info.SimName,
                estateId = info.EstateId,
                productSku = info.ProductSku,
                maxAgents = info.MaxAgents,
                waterHeight = info.WaterHeight,
                appliedSimAccess = current.SimAccess,
                appliedBillableFactor = current.BillableFactor,
                chatWhisperRange = info.ChatWhisperRange,
                chatNormalRange = info.ChatNormalRange,
                chatShoutRange = info.ChatShoutRange,
                chatFlags = info.ChatFlags,
                combatFlags = info.CombatFlags,
                handshake = owner.Regions.Handshake is { } hand
                    ? new
                    {
                        hand.SimName,
                        hand.SimOwner,
                        hand.IsEstateManager,
                        hand.SimAccess,
                        hand.BillableFactor,
                        hand.ColoName,
                        hand.ProductSku,
                        hand.ProductName,
                        hand.CpuRatio,
                        hand.RegionProtocols,
                        hand.SupportsServerBake,
                    }
                    : null,
                onDeath = info.OnDeath,
                damageThrottle = info.DamageThrottle,
                regenerationRate = info.RegenerationRate,
                regionFlagsExtended = info.RegionFlagsExtended,
                objectCapacity = stats.ObjectCapacity,
                statsCount = stats.Stats.Count,
                framesPerSecond = stats.Stats.TryGetValue(0, out var fps) ? fps : (float?)null,
                sunPhase = time.SunPhase,
            }));
        }

        private static async Task<T> WaitForAsync<T>(EventSubscription<T> subscription, CancellationToken token) where T : ClientEvent
        {
            await foreach (var item in subscription.ReadAllAsync(token))
            {
                return item;
            }

            throw new LiveCheckException("DiagnosticsEventStreamClosed");
        }
    }
}

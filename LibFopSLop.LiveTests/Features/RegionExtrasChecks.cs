using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class RegionExtrasChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var economies = owner.Subscribe<RegionEconomyEvent>();
            using var telehubs = owner.Subscribe<RegionTelehubEvent>();
            // Both messages are simulator-initiated, so this waits a bounded window instead of requesting them. A region may
            // legitimately never send either one, which is reported rather than treated as a failure.
            var economy = (await TryWaitAsync(economies, TimeSpan.FromSeconds(20), token))?.Economy ?? owner.Regions.Economy;
            EstateCovenant? covenant = null;
            string covenantCode;
            try
            {
                covenant = await owner.Parcels.GetCovenantAsync(token).WaitAsync(TimeSpan.FromSeconds(25), token);
                covenantCode = covenant.HasCovenant ? "EstateCovenantReceived" : "EstateHasNoCovenant";
            }
            catch (Exception error) when (error is ParcelException or TimeoutException)
            {
                covenantCode = "EstateCovenantNotAnswered";
            }
            var telehub = (await TryWaitAsync(telehubs, TimeSpan.FromSeconds(5), token))?.Telehub ?? owner.Regions.Telehub;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "region-extras",
                code = economy is null ? "EconomyDataNotOffered" : "EconomyDataObserved",
                region = owner.Regions.Current?.Name,
                observer = observer.Avatar.Id,
                priceUpload = economy?.PriceUpload,
                priceGroupCreate = economy?.PriceGroupCreate,
                teleportMinPrice = economy?.TeleportMinPrice,
                objectCapacity = economy?.ObjectCapacity,
                telehubOffered = telehub is not null,
                telehubObject = telehub?.ObjectId,
                telehubName = telehub?.Name,
                spawnPoints = telehub?.SpawnPoints.Count,
                covenantCode,
                covenantId = covenant?.CovenantId,
                estateName = covenant?.EstateName,
                estateOwner = covenant?.EstateOwnerId,
            }));
        }

        private static async Task<T?> TryWaitAsync<T>(EventSubscription<T> subscription, TimeSpan window, CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(stop.Token))
                {
                    return update;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return default;
        }
    }
}
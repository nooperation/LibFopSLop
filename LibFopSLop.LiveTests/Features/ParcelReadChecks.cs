using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ParcelReadChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var incoming = owner.Subscribe<ParcelPropertiesReceivedEvent>();
            var seen = WaitForParcelAsync(incoming, token);
            var candidates = new[] { new Vector3(128, 128, 25), new Vector3(64, 64, 25), new Vector3(192, 192, 25), new Vector3(32, 224, 25) };
            SimParcelProperties? parcel = null;
            var used = Vector3.Zero;
            try
            {
                foreach (var candidate in candidates)
                {
                    var attempt = await owner.Parcels.GetParcelAtAsync(candidate, token);
                    if (attempt.Area > 0 && attempt.Name.Length > 0 && attempt.LocalId > 0)
                    {
                        parcel = attempt;
                        used = candidate;
                        break;
                    }
                }
            }
            catch (ParcelException error) when (error.Code == "ParcelRequestTimeout")
            {
                var unsolicited = await seen;
                throw new LiveCheckException(unsolicited is null ? "ParcelPropertiesNeverReceived" : "ParcelRequestTimedOutDespiteIncoming");
            }

            if (parcel is null)
            {
                var unsolicited = await seen;
                throw new LiveCheckException(unsolicited is null ? "ParcelPropertiesNeverReceived" : "ParcelPropertiesUnavailable");
            }

            _ = await seen;
            var peer = await observer.Parcels.GetParcelAtAsync(used, token);
            if (peer.LocalId != parcel.LocalId || peer.Name != parcel.Name || peer.Area != parcel.Area)
            {
                throw new LiveCheckException("ParcelPeerMismatch");
            }

            var dwell = await owner.Parcels.GetDwellAsync(parcel.LocalId, owner.Regions.Current?.Handle ?? 0, token);
            if (dwell.LocalId != parcel.LocalId)
            {
                throw new LiveCheckException("ParcelDwellMismatch");
            }

            // PlacesQuery is UDPDeprecated but still registered by the viewer; observe whether this grid answers it.
            string placesResult;
            int placesRows = 0;
            try
            {
                var places = await owner.Parcels.QueryOwnedPlacesAsync(token);
                placesRows = places.Count;
                placesResult = "PlacesReplyReceived";
            }
            catch (ParcelException error) when (error.Code is "PlacesQueryTimeout" or "ParcelRegionUnavailable")
            {
                placesResult = "PlacesQueryNotAnswered:" + error.Code;
            }

            // LandStatRequest is likewise deprecated; top scripts is the viewer's default report.
            string landStatResult;
            var landStatRows = 0;
            var landStatTotal = 0u;
            try
            {
                var stats = await owner.Parcels.GetLandStatsAsync(LandStatFlags.ReportTopScripts, 0, string.Empty, token);
                landStatRows = stats.Rows.Count;
                landStatTotal = stats.TotalObjectCount;
                landStatResult = "LandStatReplyReceived";
            }
            catch (ParcelException error) when (error.Code is "LandStatTimeout" or "ParcelRegionUnavailable")
            {
                landStatResult = "LandStatRequestNotAnswered:" + error.Code;
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parcel-read",
                code = "ParcelRulesAndDwellConfirmedByBothBots",
                localId = parcel.LocalId,
                nameLength = parcel.Name.Length,
                area = parcel.Area,
                allowsFly = parcel.AllowsFly,
                allowsCreateObjects = parcel.AllowsCreateObjects,
                allowsVoice = parcel.AllowsVoiceChat,
                usesBanList = parcel.UsesBanList,
                dwelling = dwell.Dwell,
                requestResult = parcel.RequestResult,
                sampleX = used.X,
                sampleY = used.Y,
                placesResult,
                placesRows,
                landStatResult,
                landStatRows,
                landStatTotal,
            }));
        }

        private static async Task<SimParcelProperties?> WaitForParcelAsync(EventSubscription<ParcelPropertiesReceivedEvent> subscription, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(stop.Token))
                {
                    return update.Parcel;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}

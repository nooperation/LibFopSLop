using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class LandQueryChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            string placesStatus;
            var placeRows = 0;
            var placeArea = 0;
            try
            {
                var places = await owner.Parcels.QueryOwnedPlacesAsync(token);
                placeRows = places.Count;
                placeArea = places.Sum(row => row.BillableArea);
                placesStatus = "PlacesReplyReceived";
            }
            catch (ParcelException error) when (error.Code is "PlacesQueryTimeout" or "ParcelRegionUnavailable")
            {
                placesStatus = "PlacesQueryNotAnswered:" + error.Code;
            }

            var reports = new List<object>();
            foreach (var reportType in new[] { LandStatFlags.ReportTopScripts, LandStatFlags.ReportTopColliders })
            {
                try
                {
                    var report = await owner.Parcels.GetLandStatsAsync(reportType, 0, string.Empty, token);
                    reports.Add(new
                    {
                        reportType,
                        status = "LandStatReplyReceived",
                        total = report.TotalObjectCount,
                        rows = report.Rows.Count,
                        firstScore = report.Rows.FirstOrDefault()?.Score,
                        firstTaskId = report.Rows.FirstOrDefault()?.TaskId,
                    });
                }
                catch (ParcelException error) when (error.Code is "LandStatTimeout" or "ParcelRegionUnavailable")
                {
                    reports.Add(new { reportType, status = "LandStatRequestNotAnswered:" + error.Code, total = 0u, rows = 0, firstScore = (float?)null, firstTaskId = (Guid?)null });
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "land-query",
                code = "LandHoldingsAndStatQueriesExercised",
                placesStatus,
                placeRows,
                placeArea,
                reports,
            }));
        }
    }
}

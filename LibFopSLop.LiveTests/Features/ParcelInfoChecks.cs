using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ParcelInfoChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var location = client.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var parcelId = await client.Parcels.GetParcelIdAsync(location.Position, token);
            var info = await client.Parcels.RequestParcelInfoAsync(parcelId, token);
            if (info.ParcelId != parcelId || info.ActualArea <= 0 || info.SimName.Length == 0 || info.Name.Length == 0)
            {
                throw new LiveCheckException("ParcelInfoUnexpected");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parcel-info",
                code = "ParcelInfoReceived",
                parcelId = info.ParcelId,
                name = info.Name,
                sim = info.SimName,
                actualArea = info.ActualArea,
                billableArea = info.BillableArea,
                flags = info.Flags,
                dwell = info.Dwell,
                salePrice = info.SalePrice,
                global = new { x = info.GlobalPosition.X, y = info.GlobalPosition.Y, z = info.GlobalPosition.Z },
            }));
        }
    }
}

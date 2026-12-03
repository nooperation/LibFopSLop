using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class NotecardRecoveryChecks
    {
        private static readonly Guid ReportedNotecard = Guid.Parse("3c75a4d6-bdf1-265b-fa88-7b35812f3c75");

        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            try
            {
                var details = await owner.Inventory.FetchItemDetailsAsync(ReportedNotecard, InventorySource.Personal, token).ConfigureAwait(false);
                var notecard = await owner.Inventory.GetNotecardAsync(ReportedNotecard, token).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "notecard-recovery",
                    code = "ReportedNotecardRead",
                    item = details.Item.Name,
                    textLength = notecard.Text.Length,
                    embedded = notecard.Items.Count,
                }));
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or GridException or OperationCanceledException)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "notecard-recovery",
                    code = "ReportedNotecardUnavailable",
                    error = error is ObjectException objectError ? objectError.Code : error.Message,
                }));
            }
        }
    }
}

using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class SimNoticeChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            // These messages are event-driven; the check reports what the simulator sends during the window rather
            // than trying to force a notice.
            using var urls = owner.Subscribe<LoadUrlRequestedEvent>();
            using var downloads = owner.Subscribe<FileDownloadRequestedEvent>();
            using var missing = owner.Subscribe<ImageNotFoundEvent>();
            using var alerts = owner.Subscribe<SimulatorAlertEvent>();
            var counts = new int[4];
            using var window = CancellationTokenSource.CreateLinkedTokenSource(token);
            window.CancelAfter(TimeSpan.FromSeconds(10));
            var readings = new[]
            {
                Count(urls.ReadAllAsync(window.Token), counts, 0),
                Count(downloads.ReadAllAsync(window.Token), counts, 1),
                Count(missing.ReadAllAsync(window.Token), counts, 2),
                Count(alerts.ReadAllAsync(window.Token), counts, 3),
            };
            try
            {
                await Task.WhenAll(readings).WaitAsync(TimeSpan.FromSeconds(12), token);
            }
            catch (TimeoutException)
            {
                // A quiet window is the expected outcome on a sandbox region.
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "sim-notices",
                code = counts.Sum() > 0 ? "SimNoticeObserved" : "SimNoticeNotObserved",
                loadUrls = counts[0],
                downloads = counts[1],
                missingImages = counts[2],
                alerts = counts[3],
                observerRegion = observer.Regions.Current?.Name,
            }));
        }

        private static async Task Count<T>(IAsyncEnumerable<T> events, int[] counts, int index)
        {
            try
            {
                await foreach (var _ in events)
                {
                    Interlocked.Increment(ref counts[index]);
                }
            }
            catch (OperationCanceledException)
            {
                // The window closed; the count stands.
            }
        }
    }
}

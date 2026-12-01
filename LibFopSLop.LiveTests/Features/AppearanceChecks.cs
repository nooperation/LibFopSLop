using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AppearanceChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var self = await WaitForSelfAsync(owner, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "self-appearance",
                code = "SimulatorAppearanceAccepted",
                self.AppearanceVersion,
                self.CofVersion,
                flags = self.Flags,
                hoverHeight = self.HoverHeight?.ToString(),
                attachments = self.Attachments.Count,
                attachmentPoints = self.Attachments.Select(entry => (int)entry.AttachmentPoint).ToArray(),
            }));

            var observed = await WaitForSelfAsync(observer, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "self-appearance",
                code = "BothAgentsReportedTheirOwnAppearance",
                owner = new { self.CofVersion, attachments = self.Attachments.Count, hover = self.HoverHeight?.Z },
                observer = new { observed.CofVersion, attachments = observed.Attachments.Count, hover = observed.HoverHeight?.Z },
            }));
        }

        /// <summary>The appearance arrives during login, so an already connected client usually has it cached.</summary>
        private static async Task<SelfAppearance> WaitForSelfAsync(SecondLifeClient client, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (client.Appearance.Self is { } self)
                    {
                        return self;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("SelfAppearanceMissing");
            }
        }
    }
}

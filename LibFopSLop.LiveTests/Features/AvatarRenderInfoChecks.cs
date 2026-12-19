using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// AR1: the AvatarRenderInfo capability (llavatarrenderinfoaccountant.cpp:77-316). Both bots GET the region's render
    /// info; the reporter then POSTs the subject as too complex, and the subject's own GET must show the region counting
    /// an over-limit viewer (the `overlimit` it reports back to the rendered agent), with the subject's weight visible to
    /// the reporter's next GET. Finally the reporter POSTs the subject as renderable again.
    /// </summary>
    internal static class AvatarRenderInfoChecks
    {
        private const int ProbeWeight = 345678;

        public static async Task RunAsync(SecondLifeClient reporter, SecondLifeClient subject, CancellationToken token)
        {
            var subjectId = subject.Avatar.Id;
            var before = await subject.Avatar.GetRenderInfoAsync(cancellationToken: token);
            var reporterBefore = await reporter.Avatar.GetRenderInfoAsync(cancellationToken: token);
            try
            {
                var error = await reporter.Avatar.ReportRenderInfoAsync(
                    new Dictionary<Guid, AvatarRenderInfoEntry> { [subjectId] = new(ProbeWeight, true) },
                    cancellationToken: token);
                if (error is not null)
                {
                    throw new LiveCheckException("RenderInfoPostError:" + error);
                }

                AvatarRenderInfoReport? overLimitSeen = null;
                AvatarRenderInfoReport? weightSeen = null;
                var started = System.Diagnostics.Stopwatch.StartNew();
                while (started.Elapsed < TimeSpan.FromSeconds(40) && (overLimitSeen is null || weightSeen is null))
                {
                    if (overLimitSeen is null)
                    {
                        var current = await subject.Avatar.GetRenderInfoAsync(cancellationToken: token);
                        if (current.OverLimitCount > 0)
                        {
                            overLimitSeen = current;
                        }
                    }

                    if (weightSeen is null)
                    {
                        var current = await reporter.Avatar.GetRenderInfoAsync(cancellationToken: token);
                        if (current.Weights.TryGetValue(subjectId, out var weight) && weight == ProbeWeight)
                        {
                            weightSeen = current;
                        }
                    }

                    await Task.Delay(TimeSpan.FromSeconds(2), token);
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "avatar-render-info",
                    code = overLimitSeen is not null ? "Verified" : "OverLimitNotObserved",
                    before = new { before.ReportingCount, before.OverLimitCount, avatars = before.Weights.Count },
                    reporterBefore = new { reporterBefore.ReportingCount, reporterBefore.OverLimitCount, avatars = reporterBefore.Weights.Count },
                    subjectWeightBefore = reporterBefore.Weights.TryGetValue(subjectId, out var priorWeight) ? priorWeight : (int?)null,
                    after = overLimitSeen is null ? null : new { overLimitSeen.ReportingCount, overLimitSeen.OverLimitCount },
                    reportedWeightSeen = weightSeen is not null,
                    seconds = Math.Round(started.Elapsed.TotalSeconds, 1),
                }));
                if (overLimitSeen is null)
                {
                    throw new LiveCheckException("RenderInfoOverLimitNotObserved");
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await reporter.Avatar.ReportRenderInfoAsync(
                    new Dictionary<Guid, AvatarRenderInfoEntry> { [subjectId] = new(ProbeWeight, false) },
                    cancellationToken: cleanup.Token);
            }
        }
    }
}

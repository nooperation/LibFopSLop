using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class XferAbortChecks
    {
        /// <summary>
        /// Requests a simulator file that does not exist. Live 2026-12-12: Second Life neither serves nor aborts
        /// the request; it is silently ignored and the client's Xfer request times out (the viewer's
        /// llmutelist.cpp:927-929 comment documents the same missing server callback). An inbound AbortXfer
        /// would only come from an interrupted real transfer, so this feature records the observed behavior
        /// and passes on either an abort or the documented timeout.
        /// </summary>
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var fileName = "libfopslop-no-such-file-" + Guid.NewGuid().ToString("N")[..8] + ".txt";
            var outcome = "none";
            int? result = null;
            int? downloadedBytes = null;
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                var bytes = await client.Xfers.DownloadFileAsync(fileName, XferPath.Cache, stop.Token);
                outcome = "downloaded";
                downloadedBytes = bytes.Length;
            }
            catch (XferException error)
            {
                outcome = error.Code;
                result = error.Result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                outcome = "timed-out";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "xfer-abort",
                code = "MissingFileBehaviorObserved",
                fileName,
                outcome,
                result,
                downloadedBytes,
            }));

            if (outcome is not ("XferAborted" or "timed-out"))
            {
                throw new LiveCheckException("MissingXferFileWasServed");
            }
        }
    }
}

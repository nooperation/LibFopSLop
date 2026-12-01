using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Downloads the active region's RAW terrain file (llfloaterregioninfo.cpp:2115-2127). The viewer registers the
        /// destination file for the expected InitiateDownload, sends the estate "terrain" "download filename" command,
        /// then requests the simulator file with LL_PATH_NONE (llviewermessage.cpp:6758-6769).
        /// </summary>
        internal async Task<byte[]> DownloadRawTerrainAsync(string viewerFilename, CancellationToken token)
        {
            ValidateTerrainFileName(viewerFilename);

            // Subscribe before sending: the simulator may answer with InitiateDownload before the send completes.
            using var downloads = _events.Subscribe<FileDownloadRequestedEvent>(4);
            await SendEstateCommandAsync(0, "terrain", Guid.NewGuid(), ["download filename", viewerFilename], token)
                .ConfigureAwait(false);

            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                await foreach (var download in downloads.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    if (string.Equals(download.ViewerFilename, viewerFilename, StringComparison.Ordinal) == true)
                    {
                        return await RequestFileAsync(download.SimFilename, XferPath.None, token).ConfigureAwait(false);
                    }
                }

                throw new XferException("XferTimeout");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new XferException("XferTimeout");
            }
        }

        /// <summary>
        /// Uploads a RAW terrain file to the active region (llfloaterregioninfo.cpp:2128-2150). The content is registered
        /// for the simulator's RequestXfer first, mirroring LLXferManager::expectFileForTransfer, then the estate
        /// "terrain" "upload filename" command is sent. Completes when the simulator confirms the last xfer packet.
        /// </summary>
        internal async Task UploadRawTerrainAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken token)
        {
            ValidateTerrainFileName(fileName);
            if (content.Length == 0)
            {
                throw new ArgumentException("The viewer aborts an empty xfer file (LL_ERR_FILE_EMPTY).", nameof(content));
            }
            if (content.Length > XferMaximumServedBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(content), content.Length, "The served file is too large.");
            }

            // The registration must exist before the command reaches the simulator: its RequestXfer is one-shot and an
            // unapproved LL_PATH_NONE name is silently ignored (llxfermanager.cpp:820-827).
            using var serveStop = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            var serving = ServeFileAsync(fileName, content, serveStop.Token);
            try
            {
                await SendEstateCommandAsync(0, "terrain", Guid.NewGuid(), ["upload filename", fileName], token)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Wait for ServeFileAsync's finally to drop the registration before surfacing the send failure, so a
                // simulator RequestXfer cannot still match the abandoned name.
                serveStop.Cancel();
                try
                {
                    await serving.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }

                throw;
            }

            using var deadline = new CancellationTokenSource(s_xferRegistrationTimeout, _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await serving.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new XferException("XferTimeout");
            }
            finally
            {
                serveStop.Cancel();
            }
        }

        private static void ValidateTerrainFileName(string fileName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            if (fileName.Contains('\0') == true)
            {
                throw new ArgumentException("The file name cannot contain NUL.", nameof(fileName));
            }
        }
    }
}

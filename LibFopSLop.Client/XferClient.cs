namespace LibFopSLop.Client
{
    public sealed class XferClient
    {
        private readonly SecondLifeClient _client;

        internal XferClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>
        /// Downloads one simulator-side file with the legacy xfer protocol and returns its exact bytes. Path None
        /// follows a simulator InitiateDownload for a file the caller named (viewermessage.cpp:6758-6769); Cache is
        /// the mute-list and task-inventory path.
        /// </summary>
        public Task<byte[]> DownloadFileAsync(string fileName, XferPath path = XferPath.Cache,
            CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return GetConnectedSession().RequestFileAsync(fileName, path, cancellationToken);
        }

        /// <summary>
        /// Registers in-memory content under the name the simulator will request with RequestXfer, the headless
        /// equivalent of LLXferManager::expectFileForTransfer. The registration is one-shot; the task completes when
        /// the simulator confirms the last packet, aborts, or the token is cancelled. Register before sending the
        /// request that makes the simulator fetch the file (for example an estate terrain upload).
        /// </summary>
        public Task ServeFileAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return GetConnectedSession().ServeFileAsync(fileName, content, cancellationToken);
        }
    }
}

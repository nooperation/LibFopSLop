using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>ELLPath values used by RequestXfer; only the cache path is needed for server files.</summary>
    public enum XferPath : byte
    {
        None = 0,
        UserSettings = 1,
        AppSettings = 2,
        PerSlAccount = 3,
        Cache = 4,
        PerSlAccountCache = 5,
        UserData = 6,
        AppData = 7,
        PerSlAccountData = 8,
    }

    public sealed record XferProgressEvent(ulong XferId, string FileName, long ReceivedBytes) : ClientEvent;

    /// <summary>An outgoing served file finished: every packet was confirmed by the simulator.</summary>
    public sealed record XferServedEvent(ulong XferId, string FileName, int BytesSent) : ClientEvent;

    public sealed class XferException : Exception
    {
        public XferException(string code, int? result = null) : base(code)
        {
            Code = code;
            Result = result;
        }

        public string Code { get; }

        /// <summary>The simulator's AbortXfer result code when the transfer was aborted remotely.</summary>
        public int? Result { get; }
    }

    internal sealed partial class ClientSession
    {
        private static readonly TimeSpan s_xferAckTimeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan s_xferRegistrationTimeout = TimeSpan.FromSeconds(60);
        private const int XferPacketRetryLimit = 10;
        private const int XferMaximumServedBytes = 16 * 1024 * 1024;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, XferRequest> _xfers = new();
        private readonly Lock _xferServeGate = new();
        private readonly Dictionary<string, ServedFile> _xferServeFiles = new(StringComparer.Ordinal);
        private readonly Dictionary<(Guid AssetId, short AssetType), ServedFile> _xferServeAssets = [];
        private readonly Dictionary<ulong, OutgoingXfer> _outgoingXfers = [];

        /// <summary>
        /// Downloads one simulator-side file with the legacy xfer protocol and returns its exact bytes. The viewer's
        /// mute-list download asks the simulator to delete the temporary remote copy (llmutelist.cpp:931-938), and its
        /// terrain download follows InitiateDownload with LL_PATH_NONE (llviewermessage.cpp:6758-6769).
        /// </summary>
        public async Task<byte[]> RequestFileAsync(string fileName, XferPath path, CancellationToken token, bool deleteOnCompletion = false,
            ulong regionHandle = 0)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            var login = _login ?? throw new InvalidOperationException("Xfer requests require a ready session.");
            var targetRegion = regionHandle == 0 ? login.RegionHandle : regionHandle;
            var id = NewXferId();
            var request = new XferRequest(id, fileName, new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously), targetRegion);
            if (_xfers.TryAdd(id, request) == false)
            {
                throw new XferException("XferIdCollision");
            }

            try
            {
                await SendRawToRegionAsync(targetRegion, MessageId.RequestXfer,
                    SimMessages.RequestXfer(id, fileName, (byte)path, useBigPackets: false, deleteOnCompletion), true, true, token)
                    .ConfigureAwait(false);
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    return await request.Completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    throw new XferException("XferTimeout");
                }
                catch (OperationCanceledException)
                {
                    await AbortXferQuietlyAsync(id, -1, targetRegion).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _xfers.TryRemove(id, out _);
            }
        }

        private async Task AbortXferQuietlyAsync(ulong id, int result, ulong regionHandle = 0)
        {
            try
            {
                await SendRawToRegionAsync(regionHandle, MessageId.AbortXfer, SimMessages.AbortXfer(id, result), false, true, _stopToken)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        /// <summary>Sends a raw message on the active circuit or a connected neighbour circuit.</summary>
        private Task SendRawToRegionAsync(ulong regionHandle, MessageId kind, byte[] body, bool reliable, bool zeroCode, CancellationToken token)
        {
            var login = _login;
            if (login is null || regionHandle == 0 || regionHandle == login.RegionHandle)
            {
                return SendRawAsync(kind, body, reliable, zeroCode, token);
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inbox.Writer.TryWrite(new SendRawToNeighbor(regionHandle, kind, body, reliable, zeroCode, completion)) == false)
            {
                return Task.FromException(new InvalidOperationException("The session has closed."));
            }

            return completion.Task.WaitAsync(token);
        }

        private void ObserveXfer(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.RequestXfer:
                    ObserveRequestXfer(packet.Body);
                    break;
                case MessageId.ConfirmXferPacket:
                    ObserveConfirmXferPacket(packet.Body);
                    break;
                case MessageId.SendXferPacket:
                    if (SimMessages.TryReadSendXferPacket(packet.Body, out var id, out var encoded, out var data) == false
                        || data.Length > SimMessages.XferLargePayload + sizeof(int)
                        || _xfers.TryGetValue(id, out var request) == false)
                    {
                        return;
                    }

                    OnXferPacket(request, encoded, data);
                    break;
                case MessageId.AbortXfer:
                    if (SimMessages.TryReadAbortXfer(packet.Body, out var abortedId, out var result) == true
                        && _xfers.TryGetValue(abortedId, out var aborted) == true)
                    {
                        aborted.Completion.TrySetException(new XferException("XferAborted", result));
                    }

                    break;
            }
        }

        private void OnXferPacket(XferRequest request, uint encoded, ReadOnlySpan<byte> data)
        {
            var number = SimMessages.XferPacketNumber(encoded);
            if (number != request.NextPacket)
            {
                // A resend of the previous packet only needs another confirmation.
                if (number + 1 == request.NextPacket)
                {
                    _ = SendConfirmAsync(request.Id, number, request.RegionHandle);
                }

                return;
            }

            if (number == 0)
            {
                if (data.Length < sizeof(int))
                {
                    request.Completion.TrySetException(new XferException("XferHeaderInvalid"));
                    return;
                }

                request.DeclaredSize = BinaryPrimitives.ReadInt32LittleEndian(data);
                if (request.DeclaredSize < 0 || request.DeclaredSize > 16 * 1024 * 1024)
                {
                    request.Completion.TrySetException(new XferException("XferSizeInvalid"));
                    return;
                }

                request.Buffer = new byte[request.DeclaredSize];
                data = data[sizeof(int)..];
            }

            if (request.Buffer is null || request.Written + data.Length > request.Buffer.Length)
            {
                request.Completion.TrySetException(new XferException("XferDataOverflow"));
                return;
            }

            data.CopyTo(request.Buffer.AsSpan(request.Written));
            request.Written += data.Length;
            request.NextPacket = number + 1;
            _ = SendConfirmAsync(request.Id, number, request.RegionHandle);
            _events.TryWrite(new XferProgressEvent(request.Id, request.FileName, request.Written));

            if (SimMessages.IsLastXferPacket(encoded) == true)
            {
                if (request.Written != request.Buffer.Length)
                {
                    request.Completion.TrySetException(new XferException("XferIncomplete"));
                    return;
                }

                request.Completion.TrySetResult(request.Buffer);
            }
        }

        private async Task SendConfirmAsync(ulong id, uint packet, ulong regionHandle)
        {
            try
            {
                await SendRawToRegionAsync(regionHandle, MessageId.ConfirmXferPacket, SimMessages.ConfirmXferPacket(id, packet), false, true, _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        /// <summary>
        /// Registers in-memory content under the name the simulator will request with RequestXfer, mirroring
        /// LLXferManager::expectFileForTransfer plus LLXfer_File::startSend. The registration is one-shot; the task
        /// completes when the simulator confirms the last packet, aborts, or the token is cancelled.
        /// </summary>
        public async Task ServeFileAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            if (fileName.Contains('\0') == true)
            {
                throw new ArgumentException("The file name cannot contain NUL.", nameof(fileName));
            }
            if (content.Length == 0)
            {
                throw new ArgumentException("The viewer aborts an empty xfer file (LL_ERR_FILE_EMPTY).", nameof(content));
            }
            if (content.Length > XferMaximumServedBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(content), content.Length, "The served file is too large.");
            }

            var served = new ServedFile(content.ToArray());
            lock (_xferServeGate)
            {
                if (_xferServeFiles.TryAdd(fileName, served) == false)
                {
                    throw new InvalidOperationException("That file name is already registered for transfer.");
                }
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            try
            {
                await served.Completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_xferServeGate)
                {
                    if (_xferServeFiles.TryGetValue(fileName, out var current) == true && ReferenceEquals(current, served) == true)
                    {
                        _xferServeFiles.Remove(fileName);
                    }
                }
            }
        }

        private void ObserveRequestXfer(ReadOnlySpan<byte> body)
        {
            if (SimMessages.TryReadRequestXfer(body, out var request) == false)
            {
                return;
            }

            if (request.VFileId != Guid.Empty)
            {
                // Legacy asset uploads register their bytes by asset id; the viewer serves the same VFile cache entry
                // (llxfermanager.cpp:783-804). Anything not registered is refused.
                ServedFile? asset;
                lock (_xferServeGate)
                {
                    if (_xferServeAssets.TryGetValue((request.VFileId, request.VFileType), out asset) == true)
                    {
                        _xferServeAssets.Remove((request.VFileId, request.VFileType));
                    }
                }

                if (asset is null)
                {
                    SendXferControl(MessageId.AbortXfer, SimMessages.AbortXfer(request.Id, SimMessages.XferFileNotFound));
                    return;
                }

                StartOutgoingXfer(request, $"asset:{request.VFileId:D}", asset);
                return;
            }

            var fileName = request.FileName;
            var path = (XferPath)request.FilePath;
            if (path == XferPath.None && fileName.StartsWith("data/", StringComparison.Ordinal) == true)
            {
                fileName = fileName["data/".Length..];
                path = XferPath.Cache;
            }

            if (string.IsNullOrEmpty(fileName) == true)
            {
                // A memory transfer by id that was never registered: the viewer aborts with file-not-found.
                if (path == XferPath.None)
                {
                    SendXferControl(MessageId.AbortXfer, SimMessages.AbortXfer(request.Id, SimMessages.XferFileNotFound));
                }

                return;
            }

            if (path is not (XferPath.None or XferPath.Cache))
            {
                // The viewer refuses every restricted directory enum without a reply.
                return;
            }

            if (path == XferPath.Cache && IsCacheXferFileName(fileName) == false)
            {
                return;
            }

            ServedFile? served;
            lock (_xferServeGate)
            {
                if (_xferServeFiles.TryGetValue(fileName, out served) == false)
                {
                    // An unapproved LL_PATH_NONE name is logged and ignored by validateFileForTransfer.
                    return;
                }

                _xferServeFiles.Remove(fileName);
            }

            StartOutgoingXfer(request, fileName, served);
        }

        private void StartOutgoingXfer(RequestXferMessage request, string fileName, ServedFile served)
        {
            var chunkSize = request.UseBigPackets ? SimMessages.XferLargePayload : SimMessages.XferChunkSize;
            var outgoing = new OutgoingXfer(request.Id, fileName, served.Content, served.Completion, chunkSize);
            lock (_xferServeGate)
            {
                _outgoingXfers[request.Id] = outgoing;
            }

            SendOutgoingXferPacket(outgoing, 0);
        }

        /// <summary>Registers VFile bytes for a simulator RequestXfer by asset id and type.</summary>
        internal void ServeAsset(Guid assetId, short assetType, byte[] content)
        {
            var served = new ServedFile(content);
            lock (_xferServeGate)
            {
                _xferServeAssets[(assetId, assetType)] = served;
            }
        }

        internal void ForgetServedAsset(Guid assetId, short assetType)
        {
            lock (_xferServeGate)
            {
                _xferServeAssets.Remove((assetId, assetType));
            }
        }

        private void ObserveConfirmXferPacket(ReadOnlySpan<byte> body)
        {
            if (SimMessages.TryReadConfirmXferPacket(body, out var id, out var encoded) == false)
            {
                return;
            }

            var packet = SimMessages.XferPacketNumber(encoded);
            OutgoingXfer? completed = null;
            OutgoingXfer? next = null;
            var nextPacket = 0u;
            lock (_xferServeGate)
            {
                if (_outgoingXfers.TryGetValue(id, out var xfer) == false || xfer.WaitingForAck == false || xfer.Packet != packet)
                {
                    return;
                }

                xfer.WaitingForAck = false;
                xfer.AckTimer?.Dispose();
                xfer.AckTimer = null;
                if (xfer.LastPacket == true)
                {
                    _outgoingXfers.Remove(id);
                    completed = xfer;
                }
                else
                {
                    xfer.Retries = 0;
                    next = xfer;
                    nextPacket = packet + 1;
                }
            }

            if (completed is not null)
            {
                completed.Completion.TrySetResult();
                _events.TryWrite(new XferServedEvent(completed.Id, completed.FileName, completed.Content.Length));
            }
            else if (next is not null)
            {
                SendOutgoingXferPacket(next, nextPacket);
            }
        }

        private void SendOutgoingXferPacket(OutgoingXfer xfer, uint packetNumber)
        {
            byte[] body;
            lock (_xferServeGate)
            {
                if (_outgoingXfers.TryGetValue(xfer.Id, out var current) == false || ReferenceEquals(current, xfer) == false)
                {
                    return;
                }

                var offset = checked((int)(packetNumber * (uint)xfer.ChunkSize));
                if (offset >= xfer.Content.Length)
                {
                    _outgoingXfers.Remove(xfer.Id);
                    xfer.Completion.TrySetException(new XferException("XferIncomplete", SimMessages.XferEof));
                    return;
                }

                var length = Math.Min(xfer.ChunkSize, xfer.Content.Length - offset);
                var first = packetNumber == 0;
                var data = new byte[length + (first ? sizeof(int) : 0)];
                if (first == true)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(data, xfer.Content.Length);
                }

                xfer.Content.AsSpan(offset, length).CopyTo(data.AsSpan(first ? sizeof(int) : 0));
                xfer.LastPacket = offset + length >= xfer.Content.Length;
                xfer.Packet = packetNumber;
                xfer.WaitingForAck = true;
                body = SimMessages.SendXferPacket(xfer.Id, SimMessages.EncodeXferPacketNumber(packetNumber, xfer.LastPacket), data);
            }

            SendXferControl(MessageId.SendXferPacket, body);
            lock (_xferServeGate)
            {
                xfer.AckTimer?.Dispose();
                xfer.AckTimer = _services.Time.CreateTimer(_ => OnOutgoingXferTimeout(xfer), null, s_xferAckTimeout,
                    Timeout.InfiniteTimeSpan);
            }
        }

        private void OnOutgoingXferTimeout(OutgoingXfer xfer)
        {
            var abort = false;
            lock (_xferServeGate)
            {
                if (_outgoingXfers.TryGetValue(xfer.Id, out var current) == false || ReferenceEquals(current, xfer) == false
                    || xfer.WaitingForAck == false)
                {
                    return;
                }

                if (xfer.Retries > XferPacketRetryLimit)
                {
                    _outgoingXfers.Remove(xfer.Id);
                    xfer.AckTimer?.Dispose();
                    xfer.AckTimer = null;
                    abort = true;
                }
                else
                {
                    xfer.Retries++;
                }
            }

            if (abort == true)
            {
                // LLXfer::abort sends AbortXfer and reports LL_ERR_TCP_TIMEOUT to its callback.
                SendXferControl(MessageId.AbortXfer, SimMessages.AbortXfer(xfer.Id, SimMessages.XferTcpTimeout));
                xfer.Completion.TrySetException(new XferException("XferTcpTimeout", SimMessages.XferTcpTimeout));
                return;
            }

            SendOutgoingXferPacket(xfer, xfer.Packet);
        }

        private void SendXferControl(MessageId kind, byte[] body)
        {
            var send = SendRawAsync(kind, body, false, true, _stopToken);
            _ = send.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        /// <summary>LLXferManager::verify_cache_filename: 5-50 chars, alphanumeric/_/- up to a .tmp suffix.</summary>
        private static bool IsCacheXferFileName(string fileName)
        {
            if (fileName.Length is < 5 or > 50 || fileName.EndsWith(".tmp", StringComparison.Ordinal) == false)
            {
                return false;
            }

            foreach (var character in fileName.AsSpan(0, fileName.Length - 4))
            {
                if (char.IsAsciiLetterOrDigit(character) == false && character != '_' && character != '-')
                {
                    return false;
                }
            }

            return true;
        }

        private static ulong NewXferId()
        {
            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            var id = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            return id == 0 ? 1UL : id;
        }

        private sealed class XferRequest(ulong id, string fileName, TaskCompletionSource<byte[]> completion, ulong regionHandle)
        {
            public ulong Id { get; } = id;
            public string FileName { get; } = fileName;
            public TaskCompletionSource<byte[]> Completion { get; } = completion;
            public ulong RegionHandle { get; } = regionHandle;
            public int DeclaredSize { get; set; }
            public byte[]? Buffer { get; set; }
            public int Written { get; set; }
            public uint NextPacket { get; set; }
        }

        private sealed class ServedFile
        {
            public ServedFile(byte[] content)
                : this(content, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            {
            }

            public ServedFile(byte[] content, TaskCompletionSource completion)
            {
                Content = content;
                Completion = completion;
            }

            public byte[] Content { get; }
            public TaskCompletionSource Completion { get; }
        }

        private sealed class OutgoingXfer(ulong id, string fileName, byte[] content, TaskCompletionSource completion, int chunkSize)
        {
            public ulong Id { get; } = id;
            public string FileName { get; } = fileName;
            public byte[] Content { get; } = content;
            public TaskCompletionSource Completion { get; } = completion;
            public int ChunkSize { get; } = chunkSize;
            public uint Packet { get; set; }
            public bool LastPacket { get; set; }
            public bool WaitingForAck { get; set; }
            public int Retries { get; set; }
            public ITimer? AckTimer { get; set; }
        }
    }
}

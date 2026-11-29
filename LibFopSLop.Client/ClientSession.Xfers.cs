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
        private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, XferRequest> _xfers = new();

        /// <summary>Downloads one simulator-side file with the legacy xfer protocol and returns its exact bytes.</summary>
        public async Task<byte[]> RequestFileAsync(string fileName, XferPath path, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentOutOfRangeException.ThrowIfEqual(path, XferPath.None);
            var id = NewXferId();
            var request = new XferRequest(id, fileName, new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_xfers.TryAdd(id, request) == false)
            {
                throw new XferException("XferIdCollision");
            }

            try
            {
                await SendRawAsync(MessageId.RequestXfer,
                    SimMessages.RequestXfer(id, fileName, (byte)path, false), true, true, token).ConfigureAwait(false);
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
                    await AbortXferQuietlyAsync(id, -1).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _xfers.TryRemove(id, out _);
            }
        }

        private async Task AbortXferQuietlyAsync(ulong id, int result)
        {
            try
            {
                await SendRawAsync(MessageId.AbortXfer, SimMessages.AbortXfer(id, result), false, true, _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        private void ObserveXfer(Packet packet)
        {
            switch (packet.Message)
            {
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
                    _ = SendConfirmAsync(request.Id, number);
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
            _ = SendConfirmAsync(request.Id, number);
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

        private async Task SendConfirmAsync(ulong id, uint packet)
        {
            try
            {
                await SendRawAsync(MessageId.ConfirmXferPacket, SimMessages.ConfirmXferPacket(id, packet), false, true, _stopToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        private static ulong NewXferId()
        {
            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            var id = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
            return id == 0 ? 1UL : id;
        }

        private sealed class XferRequest(ulong id, string fileName, TaskCompletionSource<byte[]> completion)
        {
            public ulong Id { get; } = id;
            public string FileName { get; } = fileName;
            public TaskCompletionSource<byte[]> Completion { get; } = completion;
            public int DeclaredSize { get; set; }
            public byte[]? Buffer { get; set; }
            public int Written { get; set; }
            public uint NextPacket { get; set; }
        }
    }
}

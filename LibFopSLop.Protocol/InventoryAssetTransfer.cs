using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Protocol
{
    public sealed record InventoryAssetData(Guid AssetId, ReadOnlyMemory<byte> Data, int PacketCount);

    public sealed class InventoryAssetTransferException : Exception
    {
        public InventoryAssetTransferException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    /// <summary>One actor-owned, bounded inventory-asset receiver. Completion/cancellation is safe to observe from another thread.</summary>
    public sealed class InventoryAssetTransfer
    {
        private const int MaximumPacketBytes = 2048;
        private const int MaximumDelayedPackets = 100;
        private const int MaximumPacketCount = 2048;
        private const int StatusOk = 0;
        private const int StatusDone = 1;
        private readonly SimInventoryAssetParameters _parameters;
        private readonly int _maximumBytes;
        private readonly TaskCompletionSource<InventoryAssetData> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SortedDictionary<int, SimTransferData> _pending = [];
        private readonly Dictionary<int, (int Offset, int Length, int Status)> _processed = [];
        private byte[]? _buffer;
        private Guid _assetId;
        private int _nextPacket;
        private int _written;
        private int _pendingBytes;

        public InventoryAssetTransfer(Guid id, SimInventoryAssetParameters parameters, int maximumBytes)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            ArgumentNullException.ThrowIfNull(parameters);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
            Id = id;
            _parameters = parameters;
            _maximumBytes = maximumBytes;
        }

        public Guid Id { get; }
        public Task<InventoryAssetData> Completion => _completion.Task;

        public void Cancel()
        {
            _completion.TrySetCanceled();
        }

        public void Receive(Packet packet)
        {
            if (_completion.Task.IsCompleted == true)
            {
                return;
            }

            try
            {
                switch (packet.Message)
                {
                    case MessageId.TransferInfo:
                        if (SimMessages.TryReadTransferInfo(packet.Body, out var info) == false)
                        {
                            throw Failure("InventoryAssetTransferMalformedInfo");
                        }
                        AcceptInfo(info);
                        break;
                    case MessageId.TransferPacket:
                        if (SimMessages.TryReadTransferData(packet.Body, out var data) == false)
                        {
                            throw Failure("InventoryAssetTransferMalformedPacket");
                        }
                        AcceptData(data);
                        break;
                    case MessageId.TransferAbort:
                        if (SimMessages.TryReadTransferAbort(packet.Body, out var id, out var channel) == false)
                        {
                            throw Failure("InventoryAssetTransferMalformedAbort");
                        }
                        if (id == Id && channel == SimMessages.AssetTransferChannel)
                        {
                            throw Failure("InventoryAssetTransferAborted");
                        }
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(packet));
                }
            }
            catch (InventoryAssetTransferException error)
            {
                _completion.TrySetException(error);
            }
        }

        private void AcceptInfo(SimTransferInfo info)
        {
            if (info.TransferId != Id || info.Channel != SimMessages.AssetTransferChannel)
            {
                return;
            }
            if (info.Status != StatusOk)
            {
                throw Reject(info.Status);
            }
            // LLTransferManager services replies for any transfer id on the channel and ignores TargetType;
            // only the declared size matters here.
            if (info.Size < 0 || info.Size > _maximumBytes)
            {
                throw Failure("InventoryAssetTransferInvalidSizeOrTarget");
            }

            var assetId = _parameters.AssetId;
            if (info.Parameters.IsEmpty == false)
            {
                if (SimMessages.TryReadInventoryAssetParameters(info.Parameters.Span, out var resolved) == false
                    || resolved.AgentId != _parameters.AgentId
                    || resolved.SessionId != _parameters.SessionId
                    || resolved.OwnerId != _parameters.OwnerId
                    || resolved.ObjectId != _parameters.ObjectId
                    || resolved.ItemId != _parameters.ItemId
                    || resolved.AssetType != _parameters.AssetType)
                {
                    throw Failure("InventoryAssetTransferIdentityMismatch");
                }

                assetId = resolved.AssetId;
            }
            if (assetId == Guid.Empty)
            {
                throw Failure("InventoryAssetTransferMissingAssetIdentity");
            }
            if (_buffer is not null)
            {
                if (_buffer.Length != info.Size || _assetId != assetId)
                {
                    throw Failure("InventoryAssetTransferConflictingInfo");
                }
                return;
            }

            _assetId = assetId;
            if (_pendingBytes > info.Size)
            {
                throw Failure("InventoryAssetTransferSizeMismatch");
            }
            _buffer = new byte[info.Size];
            Drain();
        }

        private void AcceptData(SimTransferData data)
        {
            if (data.TransferId != Id || data.Channel != SimMessages.AssetTransferChannel)
            {
                return;
            }
            if (data.Status is not (StatusOk or StatusDone))
            {
                throw Reject(data.Status);
            }
            if (data.PacketNumber < 0 || data.PacketNumber >= MaximumPacketCount || data.Data.Length > MaximumPacketBytes)
            {
                throw Failure("InventoryAssetTransferInvalidPacket");
            }

            if (_processed.TryGetValue(data.PacketNumber, out var previous) == true)
            {
                if (previous.Status != data.Status || _buffer!.AsSpan(previous.Offset, previous.Length).SequenceEqual(data.Data.Span) == false)
                {
                    throw Failure("InventoryAssetTransferConflictingPacket");
                }
                return;
            }
            if (_pending.TryGetValue(data.PacketNumber, out var pending) == true)
            {
                if (pending.Status != data.Status || pending.Data.Span.SequenceEqual(data.Data.Span) == false)
                {
                    throw Failure("InventoryAssetTransferConflictingPacket");
                }
                return;
            }
            if ((_pending.Count >= MaximumDelayedPackets && (_buffer is null || data.PacketNumber != _nextPacket))
                || data.Data.Length > (_buffer?.Length ?? _maximumBytes) - _pendingBytes - _written)
            {
                throw Failure("InventoryAssetTransferBufferLimit");
            }

            _pending.Add(data.PacketNumber, data);
            _pendingBytes += data.Data.Length;
            Drain();
        }

        private void Drain()
        {
            if (_buffer is null)
            {
                return;
            }

            while (_pending.Remove(_nextPacket, out var packet) == true)
            {
                _pendingBytes -= packet.Data.Length;
                if (packet.Data.Length > _buffer.Length - _written)
                {
                    throw Failure("InventoryAssetTransferSizeMismatch");
                }

                packet.Data.Span.CopyTo(_buffer.AsSpan(_written));
                _processed.Add(_nextPacket++, (_written, packet.Data.Length, packet.Status));
                _written += packet.Data.Length;
                if (packet.Status == StatusDone)
                {
                    if (_written != _buffer.Length || _pending.Count != 0)
                    {
                        throw Failure("InventoryAssetTransferSizeMismatch");
                    }
                    if (_buffer.Length == 0)
                    {
                        // LLAssetStorage maps a zero-byte completed transfer to LL_ERR_ASSET_REQUEST_NOT_IN_DATABASE
                        // instead of returning an empty asset (llassetstorage.cpp:965-975).
                        throw Failure("InventoryAssetTransferNoData");
                    }

                    _completion.TrySetResult(new InventoryAssetData(_assetId, _buffer, _processed.Count));
                    return;
                }
            }
        }

        private static InventoryAssetTransferException Reject(int status) => status switch
        {
            -2 => Failure("InventoryAssetTransferUnknownSource"),
            -3 => Failure("InventoryAssetTransferPermissionsDenied"),
            3 => Failure("InventoryAssetTransferAborted"),
            _ => Failure("InventoryAssetTransferRejected"),
        };

        private static InventoryAssetTransferException Failure(string code)
        {
            return new InventoryAssetTransferException(code);
        }
    }
}

using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Protocol
{
    /// <summary>
    /// Receives one simulator estate asset (the covenant notecard) over the asset transfer channel. The estate source
    /// does not echo an inventory item identity, so the caller supplies the expected asset id from EstateCovenantReply.
    /// </summary>
    public sealed class EstateAssetTransfer
    {
        private const int MaximumPacketBytes = 2048;
        private const int MaximumDelayedPackets = 100;
        private const int MaximumPacketCount = 4096;
        private const int StatusOk = 0;
        private const int StatusDone = 1;
        private readonly Guid _assetId;
        private readonly int _maximumBytes;
        private readonly TaskCompletionSource<InventoryAssetData> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SortedDictionary<int, SimTransferData> _pending = [];
        private readonly Dictionary<int, (int Offset, int Length, int Status)> _processed = [];
        private byte[]? _buffer;
        private int _nextPacket;
        private int _written;
        private int _pendingBytes;

        public EstateAssetTransfer(Guid id, Guid assetId, int maximumBytes)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(assetId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
            Id = id;
            _assetId = assetId;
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
                            throw Failure("EstateAssetTransferMalformedInfo");
                        }
                        AcceptInfo(info);
                        break;
                    case MessageId.TransferPacket:
                        if (SimMessages.TryReadTransferData(packet.Body, out var data) == false)
                        {
                            throw Failure("EstateAssetTransferMalformedPacket");
                        }
                        AcceptData(data);
                        break;
                    case MessageId.TransferAbort:
                        if (SimMessages.TryReadTransferAbort(packet.Body, out var abortId, out var channel) == false)
                        {
                            throw Failure("EstateAssetTransferMalformedAbort");
                        }
                        if (abortId == Id && channel == SimMessages.AssetTransferChannel)
                        {
                            throw Failure("EstateAssetTransferAborted");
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
            // The viewer's VFile target is type 2; some simulators have historically reported 0 for file targets.
            if (info.TargetType is not (0 or 2) || info.Size < 0 || info.Size > _maximumBytes)
            {
                throw Failure("EstateAssetTransferInvalidSizeOrTarget");
            }
            if (_buffer is not null)
            {
                if (_buffer.Length != info.Size)
                {
                    throw Failure("EstateAssetTransferConflictingInfo");
                }
                return;
            }
            if (_pendingBytes > info.Size)
            {
                throw Failure("EstateAssetTransferSizeMismatch");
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
                throw Failure("EstateAssetTransferInvalidPacket");
            }

            if (_processed.TryGetValue(data.PacketNumber, out var previous) == true)
            {
                if (previous.Status != data.Status || _buffer!.AsSpan(previous.Offset, previous.Length).SequenceEqual(data.Data.Span) == false)
                {
                    throw Failure("EstateAssetTransferConflictingPacket");
                }
                return;
            }
            if (_pending.TryGetValue(data.PacketNumber, out var existing) == true)
            {
                if (existing.Status != data.Status || existing.Data.Span.SequenceEqual(data.Data.Span) == false)
                {
                    throw Failure("EstateAssetTransferConflictingPacket");
                }
                return;
            }
            if ((_pending.Count >= MaximumDelayedPackets && (_buffer is null || data.PacketNumber != _nextPacket))
                || data.Data.Length > (_buffer?.Length ?? _maximumBytes) - _pendingBytes - _written)
            {
                throw Failure("EstateAssetTransferBufferLimit");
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
                    throw Failure("EstateAssetTransferSizeMismatch");
                }

                packet.Data.Span.CopyTo(_buffer.AsSpan(_written));
                _processed.Add(_nextPacket++, (_written, packet.Data.Length, packet.Status));
                _written += packet.Data.Length;
                if (packet.Status == StatusDone)
                {
                    if (_written != _buffer.Length || _pending.Count != 0)
                    {
                        throw Failure("EstateAssetTransferSizeMismatch");
                    }

                    _completion.TrySetResult(new InventoryAssetData(_assetId, _buffer, _processed.Count));
                    return;
                }
            }
        }

        private static InventoryAssetTransferException Reject(int status) => status switch
        {
            -2 => Failure("EstateAssetTransferUnknownSource"),
            -3 => Failure("EstateAssetTransferPermissionsDenied"),
            3 => Failure("EstateAssetTransferAborted"),
            _ => Failure("EstateAssetTransferRejected"),
        };

        private static InventoryAssetTransferException Failure(string code)
        {
            return new InventoryAssetTransferException(code);
        }
    }
}

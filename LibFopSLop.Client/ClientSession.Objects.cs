using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int ObjectCommandLimit = 32;
        private readonly HashSet<uint> _objectPackets = [];
        private int _queuedObjectCommands;
        internal ObjectController Objects { get; }

        private Task QueueObjectPacketAsync(MessageId kind, byte[] body, CancellationToken token)
        {
            return QueueObjectPacketsAsync([new ObjectPacket(kind, body, true)], token);
        }

        /// <summary>
        /// Sends an object-addressed message to the simulator that owns the object, matching the viewer's
        /// getRegionHost routing. Objects not yet observed fall back to the active circuit.
        /// </summary>
        private Task QueueObjectPacketToRegionAsync(Guid objectId, MessageId kind, byte[] body, CancellationToken token, bool reliable = true)
        {
            if (Objects.TryGetRegionHandle(objectId, out var regionHandle) == false
                || _login is not { } login
                || regionHandle == login.RegionHandle)
            {
                return QueueObjectPacketsAsync([new ObjectPacket(kind, body, reliable)], token);
            }

            if (_neighbors.TryGetValue(regionHandle, out var link) == false)
            {
                throw new ObjectException("ObjectRegionUnavailable", objectId);
            }

            token.ThrowIfCancellationRequested();
            try
            {
                link.Send(kind, body, reliable);
            }
            catch (InvalidOperationException)
            {
                throw new ObjectException("ObjectRegionSendFailed", objectId);
            }

            return Task.CompletedTask;
        }

        private Task QueueObjectPacketsAsync(IReadOnlyList<ObjectPacket> packets, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedObjectCommands) > ObjectCommandLimit)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ObjectException("ObjectCommandQueueFull");
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inbox.Writer.TryWrite(new ObjectCommand(packets, token, completion)) == false)
            {
                Interlocked.Decrement(ref _queuedObjectCommands);
                throw new ObjectException("ObjectSessionClosed");
            }

            return completion.Task.WaitAsync(token);
        }

        private void HandleObjectCommand(ObjectCommand command)
        {
            Interlocked.Decrement(ref _queuedObjectCommands);
            if (command.Token.IsCancellationRequested == true)
            {
                command.Completion.TrySetCanceled(command.Token);
                return;
            }
            if (_closing == true || _ready == false || _objectPackets.Count + command.Packets.Count(packet => packet.Reliable == true) > ObjectCommandLimit)
            {
                command.Completion.TrySetException(new ObjectException("ObjectCommandUnavailable"));
                return;
            }

            foreach (var packet in command.Packets)
            {
                var zeroCoded = packet.Kind is not (MessageId.ObjectLink or MessageId.ObjectDelink or MessageId.GetScriptRunning or MessageId.SetScriptRunning or MessageId.ScriptReset
                    or MessageId.ObjectDeGrab or MessageId.AgentSit or MessageId.AgentAnimation or MessageId.MapNameRequest or MessageId.RevokePermissions or MessageId.ForceScriptControlRelease
                    or MessageId.MoveTaskInventory);
                var sequence = _circuit.Send(packet.Kind, packet.Body, packet.Reliable, zeroCoded, Now);
                if (packet.Reliable == true)
                {
                    _objectPackets.Add(sequence);
                }
            }
            command.Completion.TrySetResult();
        }

        /// <summary>
        /// Sends a relayed message on the circuit for an explicit region handle. Zero or the active handle
        /// uses the normal actor queue; neighbour handles use their linked circuit.
        /// </summary>
        private Task QueuePacketToRegionAsync(ulong regionHandle, MessageId kind, byte[] body, bool reliable, CancellationToken token)
        {
            if (regionHandle == 0 || (_login is { } login && regionHandle == login.RegionHandle))
            {
                return QueueObjectPacketsAsync([new ObjectPacket(kind, body, reliable)], token);
            }

            if (_neighbors.TryGetValue(regionHandle, out var link) == false)
            {
                throw new ObjectException("RegionUnavailable");
            }

            token.ThrowIfCancellationRequested();
            try
            {
                link.Send(kind, body, reliable);
            }
            catch (InvalidOperationException)
            {
                throw new ObjectException("RegionSendFailed");
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Actor-only explicit-region send used when a message must go back to the circuit that delivered a prompt
        /// (the viewer replies to the sender host, not necessarily the object's region). Zero or the active handle
        /// uses the main circuit; neighbour handles use their linked circuit.
        /// </summary>
        private void SendPacketFromActor(ulong regionHandle, MessageId kind, byte[] body)
        {
            if (regionHandle == 0 || (_login is { } login && regionHandle == login.RegionHandle))
            {
                _objectPackets.Add(_circuit.Send(kind, body, true, false, Now));
                return;
            }

            if (_neighbors.TryGetValue(regionHandle, out var link) == false)
            {
                throw new ObjectException("RegionUnavailable");
            }

            link.Send(kind, body, true);
        }

        /// <summary>Applies NameValuePair/RemoveNameValuePair to the observed object named by TaskData.ID.</summary>
        private void ObserveNameValueMessage(Packet packet)
        {
            if (SimMessages.TryReadNameValuePairMessage(packet.Body, out var objectId, out var pairs) == false)
            {
                return;
            }

            Objects.ApplyNameValues(objectId, pairs, packet.Message == MessageId.RemoveNameValuePair);
            // Avatars live only in the scene tracker, so apply the same pairs there.
            _scene.ApplyNameValues(objectId, pairs, packet.Message == MessageId.RemoveNameValuePair);
        }

        internal Task<Guid> DeRezObjectsAsync(IReadOnlyList<Guid> objectIds, ObjectDeRezDestination destination, Guid destinationId,
            CancellationToken token)
        {
            return Objects.DeRezAsync(objectIds, destination, _activeGroup?.GroupId ?? Guid.Empty, destinationId, token);
        }

        internal Task UndoObjectsAsync(IReadOnlyList<Guid> objectIds, bool redo, bool editLinkedParts, CancellationToken token)
        {
            return Objects.UndoAsync(objectIds, _activeGroup?.GroupId ?? Guid.Empty, redo, editLinkedParts, token);
        }

        private sealed record ObjectPacket(MessageId Kind, byte[] Body, bool Reliable);
        private sealed record ObjectCommand(IReadOnlyList<ObjectPacket> Packets, CancellationToken Token, TaskCompletionSource Completion) : Input;
    }
}

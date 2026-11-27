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

        private sealed record ObjectPacket(MessageId Kind, byte[] Body, bool Reliable);
        private sealed record ObjectCommand(IReadOnlyList<ObjectPacket> Packets, CancellationToken Token, TaskCompletionSource Completion) : Input;
    }
}

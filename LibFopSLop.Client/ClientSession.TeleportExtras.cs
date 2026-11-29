using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>TeleportProgress: one teleport stage from the simulator, keyed to this agent.</summary>
    public sealed record TeleportProgressEvent(uint Flags, string Message) : ClientEvent;

    /// <summary>
    /// ScriptTeleportRequest: a script offered a destination through <c>llMapDestination</c>/<c>llTeleportAgent</c>.
    /// The viewer only opens its map with a beacon; a client decides for itself whether to follow it.
    /// </summary>
    public sealed record ScriptTeleportRequestedEvent(string ObjectName, string SimName,
        System.Numerics.Vector3 Position, System.Numerics.Vector3 LookAt, uint Flags) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private void ObserveTeleportExtras(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.TeleportProgress:
                    if (SimMessages.TryReadTeleportProgress(packet.Body, out var progress) == true
                        && progress.AgentId == login.Agent
                        && (_pendingLocalTeleport is not null || _teleportMoving == true || Volatile.Read(ref _teleportPending) != 0))
                    {
                        _events.TryWrite(new TeleportProgressEvent(progress.Flags, progress.Message));
                    }

                    break;
                case MessageId.ScriptTeleportRequest:
                    if (SimMessages.TryReadScriptTeleportRequest(packet.Body, out var request) == true)
                    {
                        _events.TryWrite(new ScriptTeleportRequestedEvent(request.ObjectName, request.SimName,
                            request.Position, request.LookAt, request.Flags));
                    }

                    break;
            }
        }
    }
}

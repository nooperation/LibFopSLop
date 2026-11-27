using System.Net;
using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A CrossedRegion or TeleportFinish destination is replacing the active region.</summary>
    public sealed record RegionTransitionStartedEvent(string Kind, ulong RegionHandle, IPEndPoint Simulator, Vector3 Position, Vector3 LookAt) : ClientEvent;

    public sealed record RegionTransitionFailedEvent(string Kind, string Code) : ClientEvent;

    public sealed record RemoteTeleportStartedEvent(uint TeleportFlags) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Moves the session to another simulator: swappable transport and circuit, new seed, scene reset, then the
        /// ordinary startup path re-runs the handshake, movement and capability seeding for the new region.
        /// </summary>
        private async Task PromoteRegionAsync(string kind, SimulatorEndpoint simulator, string seedCapability, Vector3 position, Vector3 lookAt)
        {
            if (Interlocked.Exchange(ref _promoting, 1) != 0)
            {
                _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionInProgress"));
                return;
            }

            try
            {
                if (_login is not { } previous)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionNotConnected"));
                    return;
                }

                if (Uri.TryCreate(seedCapability, UriKind.Absolute, out var seed) == false || seed.Scheme != Uri.UriSchemeHttps)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionSeedInvalid"));
                    return;
                }

                IDatagramTransport transport;
                try
                {
                    transport = _services.OpenTransport(simulator.EndPoint);
                }
                catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException)
                {
                    _events.TryWrite(new RegionTransitionFailedEvent(kind, "RegionTransitionOpenFailed"));
                    return;
                }

                _events.TryWrite(new RegionTransitionStartedEvent(kind, simulator.RegionHandle, simulator.EndPoint, position, lookAt));
                _ready = false;
                _closing = false;

                // The old region's capability scope and neighbour links end here; the new region seeds its own.
                CloseCapabilities();
                CloseAllNeighbors("RegionChanged");
                _scene.Reset(simulator.RegionHandle);
                Objects.Reset();

                var next = new LoginData(previous.Agent, previous.Session, previous.CircuitCode, simulator.EndPoint,
                    simulator.RegionHandle, seed)
                {
                    Inventory = previous.Inventory,
                    Library = previous.Library,
                    Benefits = previous.Benefits,
                };

                var stale = _transport;
                _login = next;
                _circuit = new ReliableCircuit();
                Volatile.Write(ref _transport, transport);
                _useCircuit = null;
                _handshake = null;
                _handshakeConfirmed = false;
                _circuitConfirmed = false;
                _movementRequest = null;
                _movement = null;
                _movementRequestAcknowledged = false;
                _movementRequestExpired = false;
                _regionName = string.Empty;
                _regionFlags = 0;
                _avatarParentId = 0;
                _avatarSequence = null;
                _avatarLocalId = 0;
                _avatarPosition = position;

                _ = ReceiveAsync(transport, _stopToken);
                stale?.Dispose();

                Publish(ConnectionStage.CircuitEstablished);
                _useCircuit = _circuit.Send(MessageId.UseCircuitCode,
                    SimMessages.UseCircuit(next.CircuitCode, next.Agent, next.Session), true, false, Now);
                DrainOutput();
                _events.TryWrite(new AvatarPositionEvent(next.RegionHandle, position));
                _ = lookAt;
                await Task.CompletedTask.ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _promoting, 0);
            }
        }

        private void ObserveRegionChange(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.CrossedRegion:
                    if (SimMessages.TryReadCrossedRegion(packet.Body, out var crossed) == false
                        || crossed.AgentId != login.Agent
                        || crossed.SessionId != login.Session)
                    {
                        return;
                    }

                    _ = PromoteRegionAsync("CrossedRegion", crossed.Simulator, crossed.SeedCapability, crossed.Position, crossed.LookAt);
                    break;
                case MessageId.TeleportStart:
                    ObserveRemoteTeleport(packet, login);
                    break;
                case MessageId.TeleportFinish:
                    if (SimMessages.TryReadTeleportFinish(packet.Body, out var finish) == false || finish.AgentId != login.Agent)
                    {
                        return;
                    }

                    _ = PromoteRegionAsync("TeleportFinish", finish.Simulator, finish.SeedCapability, _avatarPosition ?? Vector3.Zero, Vector3.Zero);
                    break;
            }
        }
    }
}

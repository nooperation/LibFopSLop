using System.Collections.Concurrent;
using System.Net;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const int MaximumNeighborLinks = 8;
        private readonly ConcurrentDictionary<ulong, NeighborRegionLink> _neighbors = new();

        /// <summary>The active region identity, or null before entry.</summary>
        public CurrentRegion? CurrentRegion
        {
            get
            {
                if (_login is not { } login || _ready == false)
                {
                    return null;
                }

                return new CurrentRegion(login.RegionHandle, _regionName, _regionFlags)
                {
                    RegionId = _regionId,
                    ObjectCapacity = _regionObjectCapacity,
                    SimAccess = _regionSimAccess,
                    WaterHeight = _regionWaterHeight,
                    BillableFactor = _regionBillableFactor,
                };
            }
        }

        /// <summary>Announced neighbour regions, keyed by region handle.</summary>
        public IReadOnlyList<ulong> NeighborRegions => _neighbors.Keys.ToArray();

        private void ObserveRegionTransition(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    if (SimMessages.TryReadEnableSimulator(packet.Body, out var simulator) == true)
                    {
                        ObserveEnableSimulatorLlsd(simulator);
                    }

                    break;
                case MessageId.DisableSimulator:
                    if (SimMessages.TryReadDisableSimulator(packet.Body, out var acknowledged) == false || acknowledged == false)
                    {
                        return;
                    }

                    // DisableSimulator is sender-scoped. A message from the active simulator disables that
                    // region, not its neighbours; neighbour links close themselves through CloseNeighbor.
                    // The viewer force-disconnects the agent when its current region is disabled.
                    Fail("SimulatorDisabled");
                    break;
            }
        }

        /// <summary>Applies EnableSimulator from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveEnableSimulatorLlsd(SimulatorEndpoint simulator)
        {
            _events.TryWrite(new NeighborRegionAnnouncedEvent(simulator.RegionHandle, simulator.EndPoint));
            _ = OpenNeighborAsync(simulator);
        }

        private async Task OpenNeighborAsync(SimulatorEndpoint simulator)
        {
            if (_login is not { } login || _closing == true)
            {
                return;
            }

            if (_neighbors.TryGetValue(simulator.RegionHandle, out var existing) == true)
            {
                if (existing.EndPoint.Equals(simulator.EndPoint) == true)
                {
                    return;
                }

                // The viewer replaces a region whose announced host changed.
                CloseNeighbor(simulator.RegionHandle, "NeighborEndpointChanged");
            }

            if (_neighbors.Count >= MaximumNeighborLinks)
            {
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborLimitReached"));
                return;
            }

            IDatagramTransport transport;
            try
            {
                transport = _services.OpenTransport(simulator.EndPoint);
            }
            catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException)
            {
                _events.TryWrite(new NeighborRegionClosedEvent(simulator.RegionHandle, "NeighborCircuitOpenFailed"));
                return;
            }

            var regionHandle = simulator.RegionHandle;
            var link = NeighborRegionLink.Start(transport, simulator.EndPoint, regionHandle, login.CircuitCode,
                login.Agent, login.Session, _services.Time, _started, _stopToken, update => _events.TryWrite(update),
                packet => _inbox.Writer.TryWrite(new NeighborPacket(regionHandle, packet)), CloseNeighbor);
            if (_neighbors.TryAdd(simulator.RegionHandle, link) == false)
            {
                await link.DisposeAsync().ConfigureAwait(false);
            }
        }

        private sealed record NeighborPacket(ulong RegionHandle, Packet Packet) : Input;

        /// <summary>Applies the neighbour traffic the viewer would process for its child-region objects and scripts.</summary>
        private void HandleNeighborPayload(Packet packet, ulong regionHandle, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    ObserveRegionTransition(packet);
                    break;
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed or MessageId.ObjectUpdateCached or MessageId.ImprovedTerseObjectUpdate:
                    Objects.Observe(packet, regionHandle);
                    ApplyPostponedAttachedSounds();
                    _scene.Observe(packet, regionHandle);
                    break;
                case MessageId.KillObject:
                    Objects.Observe(packet, regionHandle);
                    _scene.Observe(packet, regionHandle);
                    break;
                case MessageId.ObjectProperties:
                    Objects.Observe(packet, regionHandle);
                    break;
                case MessageId.NameValuePair or MessageId.RemoveNameValuePair:
                    ObserveNameValueMessage(packet);
                    break;
                case MessageId.ObjectPropertiesFamily:
                    ObserveObjectPropertiesFamily(packet);
                    break;
                case MessageId.AvatarAnimation when _ready == true && _closing == false:
                    ObserveAvatarAnimations(packet, login, regionHandle);
                    break;
                case MessageId.AvatarAppearance when _ready == true && _closing == false:
                    // Peer appearances arrive on the avatar's region circuit, including neighbours.
                    ObserveAvatarAppearance(packet, login.Agent);
                    break;
                case MessageId.ObjectAnimation when _ready == true && _closing == false:
                    ObserveObjectAnimation(packet);
                    break;
                case MessageId.ImprovedInstantMessage when _ready == true && _closing == false:
                    PublishInstantMessage(packet.Body, login.Agent, regionHandle);
                    break;
                case MessageId.OfferCallingCard when _ready == true && _closing == false:
                    ObserveCallingCardOffer(packet, regionHandle);
                    break;
                case MessageId.ScriptDialog when _ready == true && _closing == false:
                    ObserveScriptDialog(packet, regionHandle);
                    break;
                case MessageId.ScriptQuestion when _ready == true && _closing == false:
                    ObserveScriptQuestion(packet, regionHandle);
                    break;
                case MessageId.ScriptControlChange when _ready == true && _closing == false:
                    ObserveScriptControlChanges(packet);
                    break;
                case MessageId.PayPriceReply when _ready == true && _closing == false:
                    ObservePayPrice(packet);
                    break;
                case MessageId.ParcelProperties or MessageId.ParcelDwellReply or MessageId.ParcelAccessListReply when _ready == true && _closing == false:
                    ObserveParcels(packet, regionHandle);
                    break;
                case MessageId.ParcelOverlay when _ready == true && _closing == false:
                    ObserveParcelOverlay(packet, regionHandle);
                    break;
                case MessageId.ParcelMediaUpdate or MessageId.ParcelMediaCommandMessage or MessageId.ParcelObjectOwnersReply when _ready == true && _closing == false:
                    ObserveParcels(packet, regionHandle);
                    break;
                case MessageId.CoarseLocationUpdate when _ready == true && _closing == false:
                    ObserveCoarseLocations(packet, regionHandle);
                    break;
                case MessageId.ChatFromSimulator when _receiveNearbyChat == true && _ready == true:
                    PublishChat(packet.Body);
                    break;
                case MessageId.SoundTrigger or MessageId.AttachedSound or MessageId.AttachedSoundGainChange or MessageId.PreloadSound
                    when _ready == true && _closing == false:
                    ObserveSounds(packet);
                    break;
                case MessageId.TransferInfo or MessageId.TransferPacket or MessageId.TransferAbort when _ready == true && _closing == false:
                    // The viewer's transfer manager is circuit-agnostic: replies arrive on the circuit that carries
                    // the object, which is the neighbour circuit for task-inventory assets.
                    ObserveInventoryAssetTransfer(packet);
                    ObserveEstateAssetTransfer(packet);
                    break;
                case MessageId.GenericStreamingMessage when _ready == true && _closing == false:
                    ObserveGenericStreamingMessage(packet, regionHandle);
                    break;
                case MessageId.EstateOwnerMessage when _ready == true && _closing == false:
                    ObserveEstateOwnerMessage(packet, regionHandle);
                    break;
                case MessageId.LoadURL when _ready == true && _closing == false:
                    ObserveLoadUrl(packet);
                    break;
                case MessageId.TeleportProgress or MessageId.ScriptTeleportRequest when _ready == true && _closing == false:
                    ObserveTeleportExtras(packet, login);
                    break;
                case MessageId.MuteListUpdate or MessageId.UseCachedMuteList when _ready == true && _closing == false:
                    ObserveMuteListNotifications(packet, regionHandle);
                    break;
                case MessageId.SendXferPacket or MessageId.AbortXfer or MessageId.ConfirmXferPacket when _ready == true && _closing == false:
                    ObserveXfer(packet);
                    break;
                case MessageId.ReplyTaskInventory when _ready == true && _closing == false:
                    ObserveReplyTaskInventory(packet);
                    break;
                case MessageId.AssetUploadComplete when _ready == true && _closing == false:
                    if (SimMessages.TryReadAssetUploadComplete(packet.Body, out var uploadedId, out var uploadedType, out var uploaded) == true)
                    {
                        ObserveLegacyAssetUploadComplete(uploadedId, uploadedType, uploaded);
                        _events.TryWrite(new AssetUploadCompletedEvent(uploadedId, uploadedType, uploaded));
                    }

                    break;
            }
        }

        /// <summary>
        /// A datagram from an endpoint with no open route. Teleports and region crossings start this way, so the
        /// transition messages are decoded and handed to the normal handlers; other traffic is ignored.
        /// </summary>
        private void ObserveUnroutedDatagram(byte[] datagram, IPEndPoint source)
        {
            if (LibFopSLop.Protocol.Wire.PacketCodec.TryDecode(datagram, out var packet) == false)
            {
                return;
            }

            if (Environment.GetEnvironmentVariable("LIBFOPSLOP_TRACE_PACKETS") == "1")
            {
                Console.Error.WriteLine($"[unrouted] {packet.Message} from {source}");
            }

            if (_login is not { } login)
            {
                return;
            }

            switch (packet.Message)
            {
                case MessageId.EnableSimulator:
                    ObserveRegionTransition(packet);
                    break;
                case MessageId.CrossedRegion or MessageId.TeleportStart or MessageId.TeleportFinish:
                    ObserveRegionChange(packet, login);
                    break;
                case MessageId.TeleportFailed:
                    ObserveRemoteTeleport(packet, login);
                    break;
            }
        }

        private void CloseNeighbor(ulong regionHandle, string code)
        {
            if (_neighbors.TryRemove(regionHandle, out var link) == true)
            {
                _ = link.DisposeAsync();
                _events.TryWrite(new NeighborRegionClosedEvent(regionHandle, code));
            }
        }

        private void CloseAllNeighbors(string code)
        {
            foreach (var handle in _neighbors.Keys.ToArray())
            {
                CloseNeighbor(handle, code);
            }
        }
    }
}

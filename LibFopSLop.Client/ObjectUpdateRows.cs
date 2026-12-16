using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The rows of one object-update packet, decoded once and shared by every observer (object controller, scene
    /// tracker, attachment tracker). Each observer used to decode the same packet itself, so a full update was
    /// parsed three times and terse updates twice, and the first decode ran inside the object controller's lock.
    /// A default instance, or one decoded for a different packet or region, falls back to decoding on demand.
    /// </summary>
    internal readonly struct ObjectUpdateRows
    {
        private readonly Packet? _packet;
        private readonly ulong _region;
        private readonly SimSceneObject[]? _objects;
        private readonly SimMessages.SimSceneDelta[]? _deltas;

        private ObjectUpdateRows(Packet packet, ulong region, SimSceneObject[]? objects, SimMessages.SimSceneDelta[]? deltas)
        {
            _packet = packet;
            _region = region;
            _objects = objects;
            _deltas = deltas;
        }

        /// <summary>Decodes full/compressed rows or terse deltas; other messages produce an empty instance.</summary>
        public static ObjectUpdateRows Decode(Packet packet, ulong region)
        {
            switch (packet.Message)
            {
                case MessageId.ObjectUpdate or MessageId.ObjectUpdateCompressed:
                    return new ObjectUpdateRows(
                        packet,
                        region,
                        SimMessages.TryReadSceneObjects(packet, region, out var objects) ? objects : null,
                        null);
                case MessageId.ImprovedTerseObjectUpdate:
                    return new ObjectUpdateRows(
                        packet,
                        region,
                        null,
                        SimMessages.TryReadSceneDeltas(packet.Body, region, out var deltas) ? deltas : null);
                default:
                    return default;
            }
        }

        public bool TryGetObjects(Packet packet, ulong region, out SimSceneObject[] objects)
        {
            if (ReferenceEquals(_packet, packet) == true && _region == region)
            {
                objects = _objects ?? [];
                return _objects is not null;
            }

            return SimMessages.TryReadSceneObjects(packet, region, out objects);
        }

        public bool TryGetDeltas(Packet packet, ulong region, out SimMessages.SimSceneDelta[] deltas)
        {
            if (ReferenceEquals(_packet, packet) == true && _region == region)
            {
                deltas = _deltas ?? [];
                return _deltas is not null;
            }

            return SimMessages.TryReadSceneDeltas(packet.Body, region, out deltas);
        }
    }
}

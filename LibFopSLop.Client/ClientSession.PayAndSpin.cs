using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>L$ price shown by the viewer's pay dialog for one object.</summary>
    public sealed record ObjectPayPrice(Guid ObjectId, int DefaultPayPrice, IReadOnlyList<int> PayButtons);

    public sealed record ObjectPayPriceEvent(ObjectPayPrice Price) : ClientEvent;

    public sealed record ObjectSpinStartedEvent(Guid ObjectId, Quaternion Rotation) : ClientEvent;

    public sealed record ObjectSpinStoppedEvent(Guid ObjectId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<ObjectPayPrice>> _payPrices = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Quaternion> _spinRotations = new();

        /// <summary>Reads the object's pay price through RequestPayPrice; no money moves.</summary>
        public async Task<ObjectPayPrice> GetPayPriceAsync(Guid objectId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var received = new TaskCompletionSource<ObjectPayPrice>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_payPrices.TryAdd(objectId, received) == false)
            {
                throw new ObjectException("PayPriceRequestInProgress", objectId);
            }

            try
            {
                await QueueObjectPacketToRegionAsync(objectId, MessageId.RequestPayPrice, SimMessages.RequestPayPrice(objectId), token).ConfigureAwait(false);
                var context = GetRegionContext();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
                try
                {
                    return await received.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
                {
                    throw new ObjectException("PayPriceTimeout", objectId);
                }
            }
            finally
            {
                _payPrices.TryRemove(objectId, out _);
            }
        }

        private void ObservePayPrice(Packet packet)
        {
            if (SimMessages.TryReadPayPriceReply(packet.Body, out var objectId, out var defaultPrice, out var buttons) == false)
            {
                return;
            }

            var price = new ObjectPayPrice(objectId, defaultPrice, buttons);
            if (_payPrices.TryGetValue(objectId, out var waiting) == true)
            {
                waiting.TrySetResult(price);
                return;
            }

            _events.TryWrite(new ObjectPayPriceEvent(price));
        }

        /// <summary>Starts the viewer's spin tool on one object; rotation updates follow with SpinToAsync.</summary>
        public async Task StartSpinAsync(Guid objectId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.ObjectSpinStart,
                SimMessages.ObjectSpinStart(login.Agent, login.Session, objectId), token, reliable: false).ConfigureAwait(false);
            var baseline = Objects.TryGetRoot(objectId, out var root) == true && root.Rotation is { } rotation
                ? rotation
                : Quaternion.Identity;
            _spinRotations[objectId] = baseline;
            _events.TryWrite(new ObjectSpinStartedEvent(objectId, baseline));
        }

        /// <summary>
        /// Applies one spin rotation step. The simulator broadcasts the new rotation through the ordinary object updates,
        /// so read <see cref="ObjectsClient.GetStateAsync"/> to confirm the result rather than assuming this send landed.
        /// </summary>
        public Task SpinToAsync(Guid objectId, Quaternion rotation, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var login = _login!;
            var normalized = Quaternion.Normalize(rotation);
            return QueueObjectPacketToRegionAsync(objectId, MessageId.ObjectSpinUpdate,
                SimMessages.ObjectSpinUpdate(login.Agent, login.Session, objectId, normalized), token, reliable: false);
        }

        /// <summary>
        /// Composes the viewer spin tool's mouse deltas onto the rotation captured by StartSpinAsync: yaw around global up,
        /// then pitch around the supplied camera-left axis, both multiplied onto the current root rotation. Returns the
        /// absolute rotation sent in ObjectSpinUpdate.
        /// </summary>
        public Task<Quaternion> SpinByAsync(Guid objectId, float yawRadians, float pitchRadians, Vector3 pitchAxis,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (float.IsFinite(yawRadians) == false || float.IsFinite(pitchRadians) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(yawRadians), "Spin deltas must be finite.");
            }
            if (float.IsFinite(pitchAxis.X) == false || float.IsFinite(pitchAxis.Y) == false
                || float.IsFinite(pitchAxis.Z) == false || pitchAxis.LengthSquared() < 1e-12f)
            {
                throw new ArgumentOutOfRangeException(nameof(pitchAxis), "The pitch axis must be a finite nonzero vector.");
            }
            if (_spinRotations.TryGetValue(objectId, out var current) == false)
            {
                throw new ObjectException("ObjectSpinNotStarted", objectId);
            }

            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yawRadians);
            var pitch = Quaternion.CreateFromAxisAngle(Vector3.Normalize(pitchAxis), pitchRadians);
            // LLQuaternion's a*b is Hamilton b*a, so the viewer's mSpinRotation * yaw * pitch applies the deltas
            // about world axes after the current rotation. Concatenate(q1, q2) rotates by q1 and then q2.
            var next = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(current, yaw), pitch));
            _spinRotations[objectId] = next;
            var login = _login!;
            return SendSpinAndReturnAsync(login, objectId, next, token);
        }

        private async Task<Quaternion> SendSpinAndReturnAsync(LoginData login, Guid objectId, Quaternion rotation,
            CancellationToken token)
        {
            await QueueObjectPacketToRegionAsync(objectId, MessageId.ObjectSpinUpdate,
                SimMessages.ObjectSpinUpdate(login.Agent, login.Session, objectId, rotation), token, reliable: false)
                .ConfigureAwait(false);
            return rotation;
        }

        public async Task StopSpinAsync(Guid objectId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var login = _login!;
            await QueueObjectPacketToRegionAsync(objectId, MessageId.ObjectSpinStop,
                SimMessages.ObjectSpinStop(login.Agent, login.Session, objectId), token, reliable: false).ConfigureAwait(false);
            _spinRotations.TryRemove(objectId, out _);
            _events.TryWrite(new ObjectSpinStoppedEvent(objectId));
        }

    }
}

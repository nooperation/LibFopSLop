using System.Numerics;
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
                await SendRawAsync(MessageId.RequestPayPrice, SimMessages.RequestPayPrice(objectId), true, false, token).ConfigureAwait(false);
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
            await Objects.SendAsync(MessageId.ObjectSpinStart,
                SimMessages.ObjectSpinStart(login.Agent, login.Session, objectId), token).ConfigureAwait(false);
            _events.TryWrite(new ObjectSpinStartedEvent(objectId, Quaternion.Identity));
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
            return Objects.SendAsync(MessageId.ObjectSpinUpdate,
                SimMessages.ObjectSpinUpdate(login.Agent, login.Session, objectId, normalized), token);
        }

        public async Task StopSpinAsync(Guid objectId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            var login = _login!;
            await Objects.SendAsync(MessageId.ObjectSpinStop,
                SimMessages.ObjectSpinStop(login.Agent, login.Session, objectId), token).ConfigureAwait(false);
            _events.TryWrite(new ObjectSpinStoppedEvent(objectId));
        }

    }
}

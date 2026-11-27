using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>The region estate's covenant identity, name and owner (EstateCovenantReply).</summary>
    public sealed record EstateCovenant(Guid CovenantId, uint CovenantTimestamp, string EstateName, Guid EstateOwnerId)
    {
        /// <summary>True when the estate has a covenant asset; the reply also arrives with a null id.</summary>
        public bool HasCovenant => CovenantId != Guid.Empty;
    }

    /// <summary>Published whenever the region reports its estate covenant.</summary>
    public sealed record EstateCovenantEvent(EstateCovenant Covenant) : ClientEvent;

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Requests the estate covenant (EstateCovenantRequest) and reads EstateCovenantReply. The viewer sends this from its
        /// land, buy-land, region-info and place-profile floaters, and the reply is the same for every agent in the region.
        /// </summary>
        public async Task<EstateCovenant> GetEstateCovenantAsync(CancellationToken token)
        {
            var login = _login!;
            using var subscription = _events.Subscribe<EstateCovenantEvent>(4);
            await SendRawAsync(MessageId.EstateCovenantRequest,
                SimMessages.EstateCovenantRequest(login.Agent, login.Session), true, false, token).ConfigureAwait(false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(linked.Token).ConfigureAwait(false))
                {
                    return update.Covenant;
                }

                throw new ParcelException("EstateCovenantClosed");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new ParcelException("EstateCovenantTimeout");
            }
        }

        private void ObserveEstateCovenant(Packet packet)
        {
            if (SimMessages.TryReadEstateCovenant(packet.Body, out var covenant) == false)
            {
                return;
            }

            _events.TryWrite(new EstateCovenantEvent(
                new EstateCovenant(covenant.CovenantId, covenant.CovenantTimestamp, covenant.EstateName, covenant.EstateOwnerId)));
        }
    }
}
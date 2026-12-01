using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Published for every parsed EstateOwnerMessage command or reply on the main or a neighbour circuit.</summary>
    public sealed record EstateOwnerMessageReceivedEvent(SimEstateOwnerMessage Message, ulong RegionHandle) : ClientEvent;

    public sealed class EstateException : Exception
    {
        public EstateException(string code) : base(code)
        {
            Code = code;
        }

        public EstateException(string code, Exception inner) : base(code, inner)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Sends one EstateOwnerMessage command (llfloaterregioninfo.cpp:855-886) after the viewer's
        /// canManageEstate gate: the agent must be the region owner or an estate manager. The TransactionID is
        /// null; an empty parameter list still sends one empty Parameter row. Replies arrive as
        /// <see cref="EstateOwnerMessageReceivedEvent"/> and are matched by the caller's invoice.
        /// </summary>
        internal Task SendEstateCommandAsync(ulong regionHandle, string method, Guid invoice, IReadOnlyList<string> parameters, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Sending an estate command requires a ready session.");
            RequireEstatePermission(regionHandle);
            return SendRawToRegionAsync(
                regionHandle,
                MessageId.EstateOwnerMessage,
                SimMessages.EstateOwnerMessage(login.Agent, login.Session, method, invoice, parameters),
                reliable: true,
                zeroCode: true,
                token);
        }

        /// <summary>
        /// The viewer's canManageEstate gate: the agent must be the region owner or an estate manager. The godlike
        /// branch has no headless equivalent.
        /// </summary>
        private void RequireEstatePermission(ulong regionHandle)
        {
            var login = _login ?? throw new InvalidOperationException("An estate request requires a ready session.");
            var estate = RegionEstateState(regionHandle);
            if (estate is not { } region || (region.IsEstateManager == false && login.Agent != region.SimOwner))
            {
                throw new EstateException("EstatePermissionRequired");
            }
        }

        internal void ObserveEstateOwnerMessage(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadEstateOwnerMessage(packet.Body, out var message) == false)
            {
                return;
            }

            if (TryReadEstateInfo(message, out var estateInfo) == true)
            {
                _estateInfo = estateInfo;
                _events.TryWrite(new EstateInfoReceivedEvent(estateInfo));
            }

            _events.TryWrite(new EstateOwnerMessageReceivedEvent(message, regionHandle));
        }
    }
}

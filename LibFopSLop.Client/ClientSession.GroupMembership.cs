using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Sends the viewer's own weekly contribution for one group (SetGroupContribution). The simulator sends no direct reply,
        /// so treat this as intent; the roster is read through the existing event-queue path.
        /// </summary>
        public async Task SetGroupContributionAsync(Guid groupId, int contribution, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(contribution);
            var login = _login!;
            await SendRawAsync(MessageId.SetGroupContribution,
                SimMessages.SetGroupContribution(login.Agent, login.Session, groupId, contribution), true, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends the viewer's notice subscription and list-in-profile flag for one group (SetGroupAcceptNotices). No reply is
        /// sent; the viewer also applies both values locally, which this API leaves to the caller.
        /// </summary>
        public async Task SetGroupAcceptNoticesAsync(Guid groupId, bool acceptNotices, bool listInProfile, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            var login = _login!;
            await SendRawAsync(MessageId.SetGroupAcceptNotices,
                SimMessages.SetGroupAcceptNotices(login.Agent, login.Session, groupId, acceptNotices, listInProfile), true, false, token).ConfigureAwait(false);
        }
    }
}
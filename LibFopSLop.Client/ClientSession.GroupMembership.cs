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
            if (_groupMemberships.TryGetValue(groupId, out var membership) == false)
            {
                // LLAgent::setGroupContribution only acts on a group in mGroups.
                throw new GroupException("GroupMembershipRequired");
            }

            var login = _login!;
            _groupMemberships[groupId] = membership with { Contribution = contribution };
            await SendRawAsync(MessageId.SetGroupContribution, SimMessages.SetGroupContribution(login.Agent, login.Session, groupId, contribution), true, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends the viewer's notice subscription and list-in-profile flag for one group (SetGroupAcceptNotices) and
        /// updates the local membership state; the viewer only sends for a group in mGroups (llagent.cpp:3242-3262).
        /// </summary>
        public async Task SetGroupAcceptNoticesAsync(Guid groupId, bool acceptNotices, bool listInProfile, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(groupId, Guid.Empty);
            if (_groupMemberships.TryGetValue(groupId, out var membership) == false)
            {
                throw new GroupException("GroupMembershipRequired");
            }

            var login = _login!;
            _groupMemberships[groupId] = membership with { AcceptNotices = acceptNotices, ListInProfile = listInProfile };
            _events.TryWrite(membership with { AcceptNotices = acceptNotices, ListInProfile = listInProfile });
            await SendRawAsync(
                MessageId.SetGroupAcceptNotices,
                SimMessages.SetGroupAcceptNotices(login.Agent, login.Session, groupId, acceptNotices, listInProfile),
                true,
                false,
                token).ConfigureAwait(false);
        }
    }
}

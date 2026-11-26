using System.Diagnostics;
using System.Threading.Channels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static readonly Guid s_smokeGroup = new("79f9ab8a-7de2-bb83-06a1-e1b119307fb0");

        private static async Task<int> VerifyGroupsAsync(SmokeClientProfile first, SmokeClientProfile second, bool administration, CancellationToken token)
        {
            if (!NormalizeChatAccount(first.Username).Equals("badcoder Resident", StringComparison.OrdinalIgnoreCase)
                || !NormalizeChatAccount(second.Username).Equals("nopbot Resident", StringComparison.OrdinalIgnoreCase))
            {
                WriteSmokeEvent("group", "UnexpectedSmokeAccounts");
                return 2;
            }

            var clock = Stopwatch.StartNew();
            var owner = new SecondLifeClient(receiveNearbyChat: false);
            var member = new SecondLifeClient(receiveNearbyChat: false);
            var ownerEvents = NewGroupProbe();
            var memberEvents = NewGroupProbe();
            var observingOwner = ObserveGroupsAsync(owner, ownerEvents.Writer, 1, clock);
            var observingMember = ObserveGroupsAsync(member, memberEvents.Writer, 2, clock);
            var stage = "Login";
            var passed = false;
            LogoutOutcome[] logout;
            try
            {
                await owner.ConnectAsync(first.Username, first.Credential, first.Location ?? "last", token);
                await member.ConnectAsync(second.Username, second.Credential, second.Location ?? "last", token);
                if (administration == true)
                {
                    stage = "Administration";
                    await VerifyGroupAdministrationAsync(owner, member, memberEvents.Reader, clock, token);
                }
                else
                {
                    await VerifyGroupMessagingAndMembershipAsync();
                }

                passed = true;
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent("group", error.Code, error.Stage, clock.ElapsedMilliseconds);
            }
            catch (GridException error)
            {
                WriteSmokeEvent("group", $"{stage}:{error.Code}", elapsedMs: clock.ElapsedMilliseconds, httpStatus: error.HttpStatus);
            }
            catch (GroupException error)
            {
                WriteSmokeEvent("group", $"{stage}:{error.Code}", elapsedMs: clock.ElapsedMilliseconds);
            }
            catch (TimeoutException)
            {
                WriteSmokeEvent("group", $"{stage}TimedOut", elapsedMs: clock.ElapsedMilliseconds);
            }
            finally
            {
                logout = await Task.WhenAll(CloseChatCheckClientAsync(owner, observingOwner, 1, clock), CloseChatCheckClientAsync(member, observingMember, 2, clock));
            }

            return passed && logout.All(result => result == LogoutOutcome.PeerConfirmed) ? 0 : 1;

            async Task VerifyGroupMessagingAndMembershipAsync()
            {
                var ownerId = owner.Avatar.Id;
                var memberId = member.Avatar.Id;
                stage = "OwnerRoster";
                var roster = await owner.Groups.GetMembersAsync(s_smokeGroup, token);
                var ownerRow = roster.FirstOrDefault(row => row.AgentId == ownerId);
                if (ownerRow is null)
                {
                    WriteSmokeEvent("group", "InviterMissingFromRoster", elapsedMs: clock.ElapsedMilliseconds, count: roster.Count);
                    throw new GroupException("SmokeInviterMembershipNotVerified");
                }

                WriteSmokeEvent("group", ownerRow.IsOwner ? "OwnerVerified" : "InviterMembershipVerified", elapsedMs: clock.ElapsedMilliseconds, count: roster.Count);
                if (!roster.Any(row => row.AgentId == memberId))
                {
                    stage = "Invitation";
                    await owner.Groups.InviteAsync(s_smokeGroup, memberId, cancellationToken: token);
                    var invite = await ReadGroupProbeAsync<GroupInvitationEvent>(memberEvents.Reader, item => item.GroupId == s_smokeGroup, token);
                    WriteSmokeEvent("group", "InvitationReceived", elapsedMs: clock.ElapsedMilliseconds, client: 2);
                    stage = "Membership";
                    await member.Groups.RespondToInvitationAsync(invite.InvitationId, true, token);
                    await ReadGroupProbeAsync<GroupMembershipEvent>(memberEvents.Reader, item => item.GroupId == s_smokeGroup, token);
                    WriteSmokeEvent("group", "MembershipConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);
                }
                else
                {
                    WriteSmokeEvent("group", "AlreadyMember", elapsedMs: clock.ElapsedMilliseconds, client: 2);
                }

                stage = "GroupChatStart";
                await Task.WhenAll(owner.Groups.StartChatAsync(s_smokeGroup, token), member.Groups.StartChatAsync(s_smokeGroup, token));
                WriteSmokeEvent("group", "BothChatsOpened", elapsedMs: clock.ElapsedMilliseconds);
                stage = "OwnerChat";
                await VerifyGroupTextAsync(owner, ownerId, memberEvents.Reader, 1, clock, token);
                stage = "MemberChat";
                await VerifyGroupTextAsync(member, memberId, ownerEvents.Reader, 2, clock, token);

                stage = "RosterAndRoles";
                var memberRoster = await member.Groups.GetMembersAsync(s_smokeGroup, token);
                if (!memberRoster.Any(row => row.AgentId == ownerId) || !memberRoster.Any(row => row.AgentId == memberId && !row.IsOwner))
                {
                    throw new GroupException("JoinedRosterNotVerified");
                }

                var roles = await owner.Groups.GetRolesAsync(s_smokeGroup, token);
                var titles = await member.Groups.GetTitlesAsync(s_smokeGroup, token);
                if (roles.Count == 0 || titles.Count == 0 || !titles.All(title => roles.Any(role => role.Id == title.RoleId)))
                {
                    throw new GroupException("GroupRoleTitlesNotVerified");
                }

                WriteSmokeEvent("group", "RosterRolesAndTitlesVerified", elapsedMs: clock.ElapsedMilliseconds, count: roles.Count);
                stage = "ActiveGroup";
                await VerifyActiveGroupAsync(member, memberEvents.Reader, clock, token);
                stage = "GroupNotice";
                var subject = ProbeText();
                var notice = ProbeText();
                await owner.Groups.SendNoticeAsync(s_smokeGroup, subject, notice, token);
                await ReadGroupProbeAsync<GroupNoticeEvent>(
                    memberEvents.Reader,
                    item => item.GroupId == s_smokeGroup
                        && item.Subject == subject
                        && item.Text == notice
                        && !item.HasAttachment
                        && NormalizeChatAccount(item.SenderName).Equals("badcoder Resident", StringComparison.OrdinalIgnoreCase),
                    token);
                WriteSmokeEvent("group", "NoticeReceived", elapsedMs: clock.ElapsedMilliseconds, client: 2);

                stage = "LeaveBanDeclineAndRejoin";
                await VerifyGroupMembershipCycleAsync(owner, member, memberEvents.Reader, clock, token);
            }
        }

        private static async Task VerifyGroupMembershipCycleAsync(
            SecondLifeClient owner,
            SecondLifeClient member,
            ChannelReader<ClientEvent> events,
            Stopwatch clock,
            CancellationToken token)
        {
            var memberId = member.Avatar.Id;
            var bans = await owner.Groups.GetBansAsync(s_smokeGroup, token);
            if (bans.Contains(memberId))
            {
                throw new GroupException("SmokeTargetAlreadyBanned");
            }

            await member.Groups.RequestActiveAsync(token);
            var original = await ReadGroupProbeAsync<ActiveGroupEvent>(events, _ => true, token);
            await member.Groups.LeaveAsync(s_smokeGroup, token);
            await VerifyRosterMembershipAsync(owner, memberId, false, token);
            WriteSmokeEvent("group", "LeaveConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);

            try
            {
                await owner.Groups.SetBanAsync(s_smokeGroup, memberId, true, token);
                if (!(await owner.Groups.GetBansAsync(s_smokeGroup, token)).Contains(memberId))
                {
                    throw new GroupException("GroupBanNotConfirmed");
                }

                WriteSmokeEvent("group", "BanConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await owner.Groups.SetBanAsync(s_smokeGroup, memberId, false, cleanup.Token);
                    if ((await owner.Groups.GetBansAsync(s_smokeGroup, cleanup.Token)).Contains(memberId))
                    {
                        throw new GroupException("GroupUnbanNotConfirmed");
                    }
                }
                catch (OperationCanceledException) when (cleanup.IsCancellationRequested)
                {
                    throw new GroupException("GroupUnbanNotConfirmed");
                }

                WriteSmokeEvent("group", "UnbanConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }

            await owner.Groups.InviteAsync(s_smokeGroup, memberId, cancellationToken: token);
            var declined = await ReadGroupProbeAsync<GroupInvitationEvent>(events, item => item.GroupId == s_smokeGroup, token);
            await member.Groups.RespondToInvitationAsync(declined.InvitationId, false, token);
            await VerifyRosterMembershipAsync(owner, memberId, false, token);

            await owner.Groups.InviteAsync(s_smokeGroup, memberId, cancellationToken: token);
            var replacement = await ReadGroupProbeAsync<GroupInvitationEvent>(events,
                item => item.GroupId == s_smokeGroup && item.InvitationId != declined.InvitationId, token);
            WriteSmokeEvent("group", "DeclineAndFreshInvitationObserved", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            await member.Groups.RespondToInvitationAsync(replacement.InvitationId, true, token);
            await ReadGroupProbeAsync<GroupMembershipEvent>(events, item => item.GroupId == s_smokeGroup, token);
            await VerifyRosterMembershipAsync(owner, memberId, true, token);
            WriteSmokeEvent("group", "MembershipRestored", elapsedMs: clock.ElapsedMilliseconds, client: 2);

            if (original.GroupId == s_smokeGroup)
            {
                await member.Groups.ActivateAsync(original.GroupId, token);
                await ReadGroupProbeAsync<ActiveGroupEvent>(events, item => item.GroupId == original.GroupId, token);
                WriteSmokeEvent("group", "ActiveGroupRestoredAfterRejoin", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }
        }

        private static async Task VerifyRosterMembershipAsync(SecondLifeClient owner, Guid member, bool expected, CancellationToken token)
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var roster = await owner.Groups.GetMembersAsync(s_smokeGroup, token);
                if (roster.Any(row => row.AgentId == member) == expected)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }

            throw new GroupException(expected ? "ExpectedMemberMissingFromRoster" : "UnexpectedMemberInRoster");
        }

        private static async Task VerifyActiveGroupAsync(SecondLifeClient member, ChannelReader<ClientEvent> events, Stopwatch clock, CancellationToken token)
        {
            await member.Groups.RequestActiveAsync(token);
            var original = await ReadGroupProbeAsync<ActiveGroupEvent>(events, _ => true, token);
            var target = original.GroupId == s_smokeGroup ? Guid.Empty : s_smokeGroup;
            try
            {
                await member.Groups.ActivateAsync(target, token);
                await ReadGroupProbeAsync<ActiveGroupEvent>(events, update => update.GroupId == target, token);
                WriteSmokeEvent("group", "ActiveGroupChangeConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }
            finally
            {
                using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await member.Groups.ActivateAsync(original.GroupId, restore.Token);
                await ReadGroupProbeAsync<ActiveGroupEvent>(events, update => update.GroupId == original.GroupId, restore.Token);
                WriteSmokeEvent("group", "ActiveGroupRestored", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }
        }

        private static async Task VerifyGroupTextAsync(SecondLifeClient sender, Guid agent, ChannelReader<ClientEvent> recipient, int role, Stopwatch clock, CancellationToken token)
        {
            var text = ProbeText();
            await sender.Groups.SendChatAsync(s_smokeGroup, text, token);
            await ReadGroupProbeAsync<GroupChatMessageEvent>(recipient, item => item.GroupId == s_smokeGroup && item.SenderId == agent && item.Text == text, token);
            WriteSmokeEvent("group", "RecipientReceived", elapsedMs: clock.ElapsedMilliseconds, client: role);
        }

        private static Channel<ClientEvent> NewGroupProbe()
        {
            return Channel.CreateBounded<ClientEvent>(new BoundedChannelOptions(128)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true,
            });
        }

        private static async Task ObserveGroupsAsync(SecondLifeClient client, ChannelWriter<ClientEvent> events, int role, Stopwatch clock)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
                WriteSmokeUpdate(update, clock.ElapsedMilliseconds, role);
                if (update is GroupInvitationEvent or GroupMembershipEvent or GroupChatMessageEvent or ActiveGroupEvent or GroupNoticeEvent or GroupNoticePageEvent or RequestedGroupNoticeEvent)
                {
                    events.TryWrite(update);
                }
            }
        }

        private static async Task<T> ReadGroupProbeAsync<T>(ChannelReader<ClientEvent> events, Func<T, bool> matches, CancellationToken token) where T : ClientEvent
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                while (true)
                {
                    if (await events.ReadAsync(deadline.Token) is T update && matches(update))
                    {
                        return update;
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException();
            }
        }
    }
}

using System.Diagnostics;
using System.Threading.Channels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private static async Task VerifyGroupAdministrationAsync(SecondLifeClient owner, SecondLifeClient member, ChannelReader<ClientEvent> events, Stopwatch clock, CancellationToken token)
        {
            var ownerId = owner.GetAgentId();
            var memberId = member.GetAgentId();
            var profile = await owner.GetGroupProfileAsync(s_smokeGroup, token);
            var baseline = await owner.GetGroupRoleMembersAsync(s_smokeGroup, token);
            var roster = await owner.GetGroupMembersAsync(s_smokeGroup, token);
            if (ownerId == memberId || profile.OwnerRoleId == Guid.Empty || baseline.Contains(new GroupRoleMember(profile.OwnerRoleId, ownerId)) == false
                || baseline.Contains(new GroupRoleMember(profile.OwnerRoleId, memberId)) || roster.Any(row => row.AgentId == memberId) == false)
            {
                throw new GroupException("SmokeOwnerAndTargetNotVerified");
            }

            WriteSmokeEvent("group", "ProfileAndOwnerRoleVerified", elapsedMs: clock.ElapsedMilliseconds);
            await member.RequestGroupNoticeHistoryAsync(s_smokeGroup, token);
            var history = await ReadGroupProbeAsync<GroupNoticePageEvent>(events, item => item.GroupId == s_smokeGroup, token);
            WriteSmokeEvent("group", "NoticeHistoryPageReceived", elapsedMs: clock.ElapsedMilliseconds, count: history.Notices.Count);
            if (history.Notices.FirstOrDefault() is { } notice)
            {
                await member.RequestGroupNoticeAsync(notice.Id, token);
                await ReadGroupProbeAsync<RequestedGroupNoticeEvent>(events, item => item.Notice.GroupId == s_smokeGroup && item.Notice.Subject == notice.Subject, token);
                WriteSmokeEvent("group", "HistoricalNoticeReceived", elapsedMs: clock.ElapsedMilliseconds);
            }

            var selected = (await member.GetGroupTitlesAsync(s_smokeGroup, token)).SingleOrDefault(title => title.Selected);
            var roles = await owner.GetGroupRolesAsync(s_smokeGroup, token);
            WriteSmokeEvent("group", "BaselineRolesRead", elapsedMs: clock.ElapsedMilliseconds, count: roles.Count);
            if (roles.Count >= 10)
            {
                throw new GroupException("NoFreeGroupRoleSlot");
            }

            var name = $"Smoke {Guid.NewGuid():N}"[..17];
            try
            {
                var created = await owner.CreateGroupRoleAsync(s_smokeGroup, name, string.Empty, string.Empty, 0, token);
                var role = created.Id;
                var pair = new GroupRoleMember(role, memberId);
                await owner.UpdateGroupRoleAsync(s_smokeGroup, role, name, "Edited smoke role", "Smoke Edited", 0, token);
                await WaitForGroupStateAsync(async ct => (await owner.GetGroupRolesAsync(s_smokeGroup, ct)).Any(row => row.Id == role && row.Description == "Edited smoke role" && row.Title == "Smoke Edited" && row.Powers == 0),
                    "RoleEditNotConfirmed", token);
                await owner.SetGroupRoleMembershipAsync(s_smokeGroup, role, memberId, true, token);
                await WaitForGroupStateAsync(async ct => (await owner.GetGroupRoleMembersAsync(s_smokeGroup, ct)).Contains(pair), "RoleAssignmentNotConfirmed", token);
                await member.SelectGroupTitleAsync(s_smokeGroup, role, token);
                await WaitForGroupStateAsync(async ct => (await member.GetGroupTitlesAsync(s_smokeGroup, ct)).Any(row => row.RoleId == role && row.Selected), "TitleSelectionNotConfirmed", token);
                await owner.SetGroupRoleMembershipAsync(s_smokeGroup, role, memberId, false, token);
                await WaitForGroupStateAsync(async ct => (await owner.GetGroupRoleMembersAsync(s_smokeGroup, ct)).Contains(pair) == false, "RoleRemovalNotConfirmed", token);
                WriteSmokeEvent("group", "RoleCreateEditAssignSelectAndRemoveConfirmed", elapsedMs: clock.ElapsedMilliseconds);
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var current = await owner.GetGroupRolesAsync(s_smokeGroup, cleanup.Token);
                var scratch = current.SingleOrDefault(row => row.Name == name && roles.All(old => old.Id != row.Id));
                if (scratch is not null)
                {
                    await owner.DeleteGroupRoleAsync(s_smokeGroup, scratch.Id, cleanup.Token);
                    await WaitForGroupStateAsync(async ct => (await owner.GetGroupRolesAsync(s_smokeGroup, ct)).All(row => row.Id != scratch.Id), "ScratchRoleDeletionNotConfirmed", cleanup.Token);
                    WriteSmokeEvent("group", "ScratchRoleDeleted", elapsedMs: clock.ElapsedMilliseconds);
                }
                if (selected is not null)
                {
                    await member.SelectGroupTitleAsync(s_smokeGroup, selected.RoleId, cleanup.Token);
                }
            }

            await VerifyGroupEjectionAsync(owner, member, events, clock, baseline, selected, token);
        }

        private static async Task VerifyGroupEjectionAsync(
            SecondLifeClient owner,
            SecondLifeClient member,
            ChannelReader<ClientEvent> events,
            Stopwatch clock,
            IReadOnlyList<GroupRoleMember> baseline,
            SimGroupTitle? selected,
            CancellationToken token)
        {
            var memberId = member.GetAgentId();
            if ((await owner.GetGroupBansAsync(s_smokeGroup, token)).Contains(memberId))
            {
                throw new GroupException("SmokeTargetAlreadyBanned");
            }

            await member.RequestActiveGroupAsync(token);
            var active = await ReadGroupProbeAsync<ActiveGroupEvent>(events, _ => true, token);
            try
            {
                await owner.EjectGroupMemberAsync(s_smokeGroup, memberId, token);
                await VerifyRosterMembershipAsync(owner, memberId, false, token);
                WriteSmokeEvent("group", "EjectionConfirmed", elapsedMs: clock.ElapsedMilliseconds, client: 2);
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                if ((await owner.GetGroupMembersAsync(s_smokeGroup, cleanup.Token)).Any(row => row.AgentId == memberId) == false)
                {
                    await owner.InviteToGroupAsync(s_smokeGroup, memberId, cancellationToken: cleanup.Token);
                    var invite = await ReadGroupProbeAsync<GroupInvitationEvent>(events, item => item.GroupId == s_smokeGroup, cleanup.Token);
                    await member.RespondToGroupInvitationAsync(invite.InvitationId, true, cleanup.Token);
                    await VerifyRosterMembershipAsync(owner, memberId, true, cleanup.Token);
                    foreach (var assignment in baseline.Where(row => row.AgentId == memberId && row.RoleId != Guid.Empty))
                    {
                        await owner.SetGroupRoleMembershipAsync(s_smokeGroup, assignment.RoleId, memberId, true, cleanup.Token);
                        await WaitForGroupStateAsync(async ct => (await owner.GetGroupRoleMembersAsync(s_smokeGroup, ct)).Contains(assignment), "OriginalRoleNotRestored", cleanup.Token);
                    }

                    if (selected is not null)
                    {
                        await member.SelectGroupTitleAsync(s_smokeGroup, selected.RoleId, cleanup.Token);
                        await WaitForGroupStateAsync(async ct => (await member.GetGroupTitlesAsync(s_smokeGroup, ct)).Any(row => row.RoleId == selected.RoleId && row.Selected), "OriginalTitleNotRestored", cleanup.Token);
                    }

                    if (active.GroupId == s_smokeGroup)
                    {
                        await member.ActivateGroupAsync(s_smokeGroup, cleanup.Token);
                        await ReadGroupProbeAsync<ActiveGroupEvent>(events, item => item.GroupId == s_smokeGroup, cleanup.Token);
                    }

                    WriteSmokeEvent("group", "EjectedMemberRestored", elapsedMs: clock.ElapsedMilliseconds, client: 2);
                }
            }
        }

        private static async Task WaitForGroupStateAsync(Func<CancellationToken, Task<bool>> matches, string code, CancellationToken token)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (await matches(token))
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }

            throw new GroupException(code);
        }
    }
}

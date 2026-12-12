using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Read-only group message coverage against the sanctioned Bad Coders fixture: GroupProfileRequest/Reply,
    /// GroupRoleDataRequest/Reply, GroupTitlesRequest/Reply, GroupRoleMembersRequest/Reply and
    /// GroupNoticesListRequest/Reply. The group is selected from the membership roster because the directory has
    /// several groups with the same name. All replies must be internally consistent with the group id and the
    /// signed-in member.
    /// </summary>
    internal static class GroupReadsChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            for (var attempt = 0; attempt < 20 && client.Groups.Memberships.Count == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), token);
            }

            var membership = client.Groups.Memberships
                .FirstOrDefault(row => string.Equals(row.Name, "Bad Coders", StringComparison.OrdinalIgnoreCase))
                ?? throw new LiveCheckException("BadCodersMembershipMissing");
            var groupId = membership.GroupId;

            var profile = await client.Groups.GetProfileAsync(groupId, token);
            if (profile.Id != groupId || string.IsNullOrWhiteSpace(profile.Name)
                || profile.MemberCount < 1 || profile.RoleCount < 1 || profile.FounderId == Guid.Empty)
            {
                throw new LiveCheckException("GroupProfileReplyMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-reads",
                code = "GroupProfileRead",
                groupId,
                profile.Name,
                profile.FounderId,
                profile.OwnerRoleId,
                profile.MemberCount,
                profile.RoleCount,
                openEnrollment = profile.Settings.OpenEnrollment,
            }));

            var roles = await client.Groups.GetRolesAsync(groupId, token);
            // The simulator encodes the Everyone role with a null role id, not the group id.
            var everyone = roles.FirstOrDefault(role => string.Equals(role.Name, "Everyone", StringComparison.OrdinalIgnoreCase));
            if (roles.Count == 0 || roles.Any(role => string.IsNullOrWhiteSpace(role.Name)) || everyone is null)
            {
                throw new LiveCheckException("GroupRoleDataReplyMismatch");
            }

            var everyonePowers = everyone.Powers;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-reads",
                code = "GroupRolesRead",
                count = roles.Count,
                everyonePowers,
                roleNames = roles.Take(8).Select(role => role.Name),
            }));

            var titles = await client.Groups.GetTitlesAsync(groupId, token);
            if (titles.Count == 0 || titles.All(title => title.RoleId == Guid.Empty))
            {
                throw new LiveCheckException("GroupTitlesReplyMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-reads",
                code = "GroupTitlesRead",
                count = titles.Count,
                selected = titles.FirstOrDefault(title => title.Selected).Title,
                titles = titles.Take(8).Select(title => title.Title),
            }));

            var roleMembers = await client.Groups.GetRoleMembersAsync(groupId, token);
            var agent = client.Avatar.Id;
            // The reply lists only assigned roles (no Everyone rows); every role id must match GroupRoleDataReply
            // and the signed-in member must appear.
            var knownRoles = roles.Select(role => role.Id).ToHashSet();
            if (roleMembers.Count == 0 || roleMembers.All(row => row.AgentId != agent)
                || roleMembers.Any(row => knownRoles.Contains(row.RoleId) == false))
            {
                throw new LiveCheckException("GroupRoleMembersReplyMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-reads",
                code = "GroupRoleMembersRead",
                count = roleMembers.Count,
                assignedRoles = roleMembers.Select(row => row.RoleId).Distinct().Count(),
                selfRows = roleMembers.Count(row => row.AgentId == agent),
            }));

            using var pages = client.Subscribe<GroupNoticePageEvent>();
            IReadOnlyList<GroupNoticeSummary> notices = [];
            await client.Groups.RequestNoticeHistoryAsync(groupId, token);
            var pageReceived = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = pages.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync() == true)
                    {
                        if (reader.Current.GroupId == groupId)
                        {
                            pageReceived = true;
                            notices = reader.Current.Notices;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
                {
                }
            }

            if (pageReceived == false)
            {
                throw new LiveCheckException("GroupNoticesListReplyMissing");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-reads",
                code = "GroupNoticesListRead",
                count = notices.Count,
                first = notices.Take(4).Select(notice => new { notice.Id, notice.Subject, notice.HasAttachment }),
            }));

        }
    }
}

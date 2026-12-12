using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises GroupRoleChanges against the sanctioned Bad Coders fixture: badcoder creates a temporary role, adds
    /// nopbot to it, confirms the assignment through GroupRoleMembersRequest, removes it, confirms the removal, and
    /// deletes the role. The membership and role are reverted in a finally.
    /// </summary>
    internal static class GroupRoleChangesChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient peer, CancellationToken token)
        {
            for (var attempt = 0; attempt < 20 && owner.Groups.Memberships.Count == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), token);
            }

            var membership = owner.Groups.Memberships
                .FirstOrDefault(row => string.Equals(row.Name, "Bad Coders", StringComparison.OrdinalIgnoreCase))
                ?? throw new LiveCheckException("BadCodersMembershipMissing");
            var groupId = membership.GroupId;
            for (var attempt = 0; attempt < 20 && peer.Groups.Memberships.Count == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), token);
            }

            var peerMember = peer.Groups.Memberships.Any(row => row.GroupId == groupId);
            if (peerMember == false)
            {
                throw new LiveCheckException("PeerNotInBadCoders");
            }

            var nonce = Guid.NewGuid().ToString("N")[..6];
            SimGroupRole? role = null;
            var added = false;
            try
            {
                role = await owner.Groups.CreateRoleAsync(groupId, $"LibFopR {nonce}", "Live check role change", "Probe", 0, token);
                added = true;
                await owner.Groups.SetRoleMembershipAsync(groupId, role.Id, peer.Avatar.Id, add: true, token);
                var assigned = await WaitForMembershipAsync(owner, groupId, role.Id, peer.Avatar.Id, expect: true, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-role-changes",
                    code = "RoleAssignmentObserved",
                    role = role.Id,
                    member = peer.Avatar.Id,
                    rows = assigned,
                }));

                await owner.Groups.SetRoleMembershipAsync(groupId, role.Id, peer.Avatar.Id, add: false, token);
                var assignedAfter = await WaitForMembershipAsync(owner, groupId, role.Id, peer.Avatar.Id, expect: false, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-role-changes",
                    code = "RoleRemovalObserved",
                    role = role.Id,
                    rows = assignedAfter,
                }));
                added = false;
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                if (role is { } created)
                {
                    if (added)
                    {
                        try
                        {
                            await owner.Groups.SetRoleMembershipAsync(groupId, created.Id, peer.Avatar.Id, add: false, cleanup.Token);
                        }
                        catch (Exception)
                        {
                            // Best effort; the role deletion below also removes assignments.
                        }
                    }

                    try
                    {
                        await owner.Groups.DeleteRoleAsync(groupId, created.Id, cleanup.Token);
                    }
                    catch (Exception)
                    {
                        // Best effort; the role is uniquely named and harmless if left behind.
                    }
                }
            }
        }

        private static async Task<int> WaitForMembershipAsync(SecondLifeClient client, Guid groupId, Guid roleId, Guid agentId, bool expect, CancellationToken token)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var rows = await client.Groups.GetRoleMembersAsync(groupId, token);
                var present = rows.Any(row => row.RoleId == roleId && row.AgentId == agentId);
                if (present == expect)
                {
                    return rows.Count;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }

            throw new LiveCheckException(expect ? "RoleAssignmentNotObserved" : "RoleRemovalNotObserved");
        }
    }
}

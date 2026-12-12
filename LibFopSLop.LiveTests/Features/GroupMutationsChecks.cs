using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Group mutation messages against the sanctioned Bad Coders fixture as badcoder (an Owner-role member with all
    /// powers): UpdateGroupInfo writes the profile's settings back unchanged, GroupRoleUpdate creates and updates a
    /// temporary role (then deletes it), and GroupTitleUpdate switches the member's title to another role and
    /// restores the original. All changes are reverted.
    /// </summary>
    internal static class GroupMutationsChecks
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

            var before = await client.Groups.GetProfileAsync(groupId, token);
            await client.Groups.UpdateSettingsAsync(groupId, before.Settings, token);
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            var after = await client.Groups.GetProfileAsync(groupId, token);
            if (after.Settings != before.Settings)
            {
                throw new LiveCheckException("UpdateGroupInfoSettingsChanged");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-mutations",
                code = "UpdateGroupInfoRewroteTheSameSettings",
                groupId,
                charterLength = after.Settings.Charter.Length,
                openEnrollment = after.Settings.OpenEnrollment,
                allowPublish = after.Settings.AllowPublish,
            }));

            var nonce = Guid.NewGuid().ToString("N")[..6];
            SimGroupRole? created = null;
            try
            {
                created = await client.Groups.CreateRoleAsync(
                    groupId, $"LibFop {nonce}", "Live check role", "Probe", 0, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-mutations",
                    code = "GroupRoleUpdateCreatedTemporaryRole",
                    role = created.Id,
                    created.Name,
                    created.Title,
                }));

                await client.Groups.UpdateRoleAsync(groupId, created.Id, created.Name, "Live check role updated", "Probe2", 0, token);
                var updated = await WaitForRoleAsync(client, groupId, created.Id,
                    role => role.Description == "Live check role updated" && role.Title == "Probe2", token)
                    ?? throw new LiveCheckException("GroupRoleUpdateNotObserved");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-mutations",
                    code = "GroupRoleUpdateChangedTheRole",
                    role = updated.Id,
                    updated.Description,
                    updated.Title,
                }));

                await client.Groups.DeleteRoleAsync(groupId, created.Id, token);
                await WaitForRoleAsync(client, groupId, created.Id, null, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-mutations",
                    code = "GroupRoleUpdateDeletedTheRole",
                    role = created.Id,
                }));
                created = null;
            }
            finally
            {
                if (created is { } role)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try
                    {
                        await client.Groups.DeleteRoleAsync(groupId, role.Id, cleanup.Token);
                    }
                    catch (Exception)
                    {
                        // Best effort; the role is clearly named and harmless if left behind.
                    }
                }
            }

            var titlesBefore = await client.Groups.GetTitlesAsync(groupId, token);
            var selected = titlesBefore.FirstOrDefault(title => title.Selected);
            var alternative = titlesBefore.FirstOrDefault(title => title.Selected == false && title.RoleId != Guid.Empty);
            if (selected is null || alternative is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "group-mutations", code = "GroupTitleUpdateSkipped" }));
                return;
            }

            var originalRole = selected.RoleId;
            var switched = false;
            try
            {
                await client.Groups.SelectTitleAsync(groupId, alternative.RoleId, token);
                _ = await WaitForTitleAsync(client, groupId, alternative.RoleId, token);
                switched = true;
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "group-mutations",
                    code = "GroupTitleUpdateSelectedAnotherTitle",
                    title = alternative.Title,
                    role = alternative.RoleId,
                }));
            }
            finally
            {
                if (switched)
                {
                    using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try
                    {
                        await client.Groups.SelectTitleAsync(groupId, originalRole, restore.Token);
                        _ = await WaitForTitleAsync(client, groupId, originalRole, restore.Token);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "group-mutations",
                            code = "GroupTitleUpdateRestoredOriginalTitle",
                            role = originalRole,
                        }));
                    }
                    catch (Exception)
                    {
                        // Best effort; the selected title is visible in the group profile.
                    }
                }
            }
        }

        private static async Task<SimGroupRole?> WaitForRoleAsync(SecondLifeClient client, Guid groupId, Guid roleId,
            Func<SimGroupRole, bool>? match, CancellationToken token)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var roles = await client.Groups.GetRolesAsync(groupId, token);
                var role = roles.FirstOrDefault(candidate => candidate.Id == roleId);
                if (match is null)
                {
                    // The caller asked for absence (the deleted role no longer appears).
                    if (role is null)
                    {
                        return null;
                    }
                }
                else if (role is not null && match(role) == true)
                {
                    return role;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }

            throw new LiveCheckException("GroupRoleReadbackTimedOut");
        }

        private static async Task<SimGroupTitle> WaitForTitleAsync(SecondLifeClient client, Guid groupId, Guid roleId, CancellationToken token)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var titles = await client.Groups.GetTitlesAsync(groupId, token);
                var title = titles.FirstOrDefault(candidate => candidate.Selected);
                if (title is { } selected && selected.RoleId == roleId)
                {
                    return selected;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }

            throw new LiveCheckException("GroupTitleReadbackTimedOut");
        }
    }
}

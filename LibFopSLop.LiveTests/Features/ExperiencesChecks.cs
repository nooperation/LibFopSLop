using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ExperiencesChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var rows = await client.Experiences.SearchAsync("Linden", 0, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "experiences",
                code = "ExperienceSearchAnswered",
                count = rows.Count,
                first = rows.Count > 0 ? rows[0].PublicId : (Guid?)null,
                firstName = rows.Count > 0 ? rows[0].Name : null,
            }));

            if (rows.Count == 0)
            {
                throw new LiveCheckException("ExperienceSearchEmpty");
            }

            var allowed = await client.Experiences.GetAllowedAsync(token);
            var agent = await client.Experiences.GetAgentAsync(token);
            var admin = await client.Experiences.GetAdminAsync(token);
            var creator = await client.Experiences.GetCreatorAsync(token);
            var region = await client.Experiences.GetRegionExperiencesAsync(token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "experiences",
                code = "ExperienceListsRead",
                allowed = allowed.Experiences.Count,
                blocked = allowed.Blocked.Count,
                owned = allowed.Owned.Count,
                agent = agent.Count,
                admin = admin.Count,
                creator = creator.Count,
                regionAllowed = region.Allowed.Count,
                regionBlocked = region.Blocked.Count,
                regionTrusted = region.Trusted.Count,
                regionDefault = region.Default,
            }));

            // GroupExperiences takes a bare group id in the query and answers with experience_ids; Bad Coders is the
            // permitted read-only fixture.
            var directoryGroups = await client.Directory.FindGroupsAsync("Bad Coders", cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(25), token);
            var fixtureGroup = directoryGroups.FirstOrDefault(row => row.Name == "Bad Coders") ?? directoryGroups.FirstOrDefault();
            if (fixtureGroup is not null)
            {
                var groupExperiences = await client.Experiences.GetGroupAsync(fixtureGroup.GroupId, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "experiences",
                    code = "GroupExperiencesRead",
                    group = fixtureGroup.GroupId,
                    count = groupExperiences.Count,
                }));
            }

            // Use a searched experience rather than a default-allowed one so the round trip cannot change the defaults.
            var candidate = rows[0].PublicId;
            if (candidate != Guid.Empty)
            {
                var isAdmin = await client.Experiences.IsAdminAsync(candidate, token);
                var isContributor = await client.Experiences.IsContributorAsync(candidate, token);
                var applied = await client.Experiences.SetPreferenceAsync(candidate, "Allow", token);
                var preference = await client.Experiences.GetPreferenceAsync(candidate, token);
                var forgottenApplied = await client.Experiences.ForgetPreferenceAsync(candidate, token);
                var forgotten = await client.Experiences.GetPreferenceAsync(candidate, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "experiences",
                    code = "ExperiencePreferenceRoundTrip",
                    experience = candidate,
                    isAdmin,
                    isContributor,
                    applied,
                    preference,
                    forgottenApplied,
                    forgotten,
                }));
                if (string.Equals(preference, "Allow", StringComparison.OrdinalIgnoreCase) == false
                    || string.Equals(applied, "Allow", StringComparison.OrdinalIgnoreCase) == false)
                {
                    throw new LiveCheckException("ExperiencePreferenceNotStored");
                }
            }
            var first = rows[0].PublicId;
            var detail = await client.Experiences.GetAsync(first, token) ?? throw new LiveCheckException("ExperienceInfoMissing");
            if (detail.PublicId != first)
            {
                throw new LiveCheckException("ExperienceInfoIdentityMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "experiences",
                code = "ExperienceInfoRead",
                id = detail.PublicId,
                name = detail.Name,
                mature = detail.Mature,
                fields = detail.Fields.Entries.Count,
            }));
        }
    }
}

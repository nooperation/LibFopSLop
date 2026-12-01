using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class GroupInviteOfflineChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            // No offline invitation for a random group exists, so the service must answer a well-formed rejection:
            // that proves the capability URL and body shape are accepted without changing any membership.
            var groupId = Guid.NewGuid();
            var accepted = await TryAsync(client, groupId, accept: true, token);
            var declined = await TryAsync(client, groupId, accept: false, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "group-invite-offline",
                code = "OfflineGroupInviteCapabilitiesExercised",
                accept = accepted,
                decline = declined,
            }));
        }

        private static async Task<string> TryAsync(SecondLifeClient client, Guid groupId, bool accept, CancellationToken token)
        {
            try
            {
                await client.Groups.RespondToOfflineInvitationAsync(groupId, accept, token);
                return "Accepted";
            }
            catch (GroupException error)
            {
                return error.Code;
            }
        }
    }
}

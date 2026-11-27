using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ResidentProfileChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            var peer = await first.Avatar.GetProfileAsync(second.Avatar.Id, token);
            var opposite = await second.Avatar.GetProfileAsync(first.Avatar.Id, token);
            if (peer.AgentId != second.Avatar.Id || opposite.AgentId != first.Avatar.Id)
            {
                throw new LiveCheckException("ResidentProfilePeerMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-profile", code = "BothPeerProfileIdentitiesConfirmed" }));
        }
    }
}

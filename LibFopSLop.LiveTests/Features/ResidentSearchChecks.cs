using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ResidentSearchChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, string firstUsername, string secondUsername, CancellationToken token)
        {
            await CheckAsync(first, second.Avatar.Id, secondUsername, token);
            await CheckAsync(second, first.Avatar.Id, firstUsername, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "resident-search", code = "BothAccountNamesAndUuidLookupsConfirmed" }));
        }

        private static async Task CheckAsync(SecondLifeClient searcher, Guid expectedId, string query, CancellationToken token)
        {
            var result = await searcher.Names.SearchAsync(query, token);
            if (result.Matches.Any(name => name.AgentId == expectedId) == false)
            {
                throw new LiveCheckException("ResidentSearchPeerNotFound");
            }

            var byId = await searcher.Names.GetAsync(expectedId, token);
            if (byId.AgentId != expectedId)
            {
                throw new LiveCheckException("ResidentNameLookupPeerMismatch");
            }
        }
    }
}

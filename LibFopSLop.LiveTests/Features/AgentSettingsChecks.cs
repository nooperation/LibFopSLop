using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class AgentSettingsChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            // The login response carries three category/notification tables the viewer requests as options.
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "agent-settings",
                code = "LoginCategoryTablesRead",
                eventCategories = client.Agent.EventCategories.Count,
                eventNotifications = client.Agent.EventNotifications.Count,
                classifiedCategories = client.Agent.ClassifiedCategories.Count,
                firstClassifiedCategory = client.Agent.ClassifiedCategories.FirstOrDefault()?.Name,
            }));
            if (client.Agent.EventCategories.Count == 0 || client.Agent.ClassifiedCategories.Count == 0
                || client.Agent.ClassifiedCategories.All(category => category.Name.Length == 0))
            {
                throw new LiveCheckException("LoginCategoryTablesMissing");
            }

            // Language is the safe write here: the grid stores it per account and the viewer only mirrors it locally.
            await client.Agent.SetLanguageAsync("en", false, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "agent-settings", code = "AgentLanguageAccepted" }));

            // HomeLocation sets the account's home to the current position; the server's success flag is the confirmation.
            var location = client.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var accepted = await client.Agent.SetHomeLocationAsync(location.Position, new System.Numerics.Vector3(1, 0, 0), token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "agent-settings", code = accepted ? "HomeLocationAccepted" : "HomeLocationRejected" }));
            // The maturity write is exercised through the same capability; the echo is the only readback it offers.
            var confirmed = await client.Agent.SetMaturityPreferenceAsync(MaturityPreference.Mature, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "agent-settings",
                code = "MaturityPreferenceEchoed",
                confirmed = confirmed.ToString(),
            }));
        }
    }
}

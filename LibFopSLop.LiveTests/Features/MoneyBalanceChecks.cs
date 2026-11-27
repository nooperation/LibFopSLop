using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MoneyBalanceChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            var clients = new[] { first, second };
            for (var index = 0; index < clients.Length; index++)
            {
                var client = clients[index];
                var balance = await client.Money.GetBalanceAsync(token);
                var observed = client.Money.ObservedBalance;
                if (balance.AgentId != client.Avatar.Id
                    || balance.Success != true
                    || balance.TransactionId != Guid.Empty
                    || observed is null
                    || observed.AgentId != balance.AgentId
                    || unchecked((int)(observed.PacketSequence - balance.PacketSequence)) < 0)
                {
                    throw new LiveCheckException("MoneyBalanceReadbackMismatch");
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "money-balance",
                    code = "OwnPureBalanceReplyAndCacheConfirmed",
                    bot = index + 1,
                }));
            }
        }
    }
}

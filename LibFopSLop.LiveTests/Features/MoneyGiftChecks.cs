using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class MoneyGiftChecks
    {
        public static async Task RunAsync(SecondLifeClient payer, SecondLifeClient payee, CancellationToken token)
        {
            // One Linden: the transfer is real, so keep the amount minimal and verify both sides by balance readback.
            const int Amount = 1;
            var payerBefore = (await payer.Money.GetBalanceAsync(token)).Amount;
            var payeeBefore = (await payee.Money.GetBalanceAsync(token)).Amount;
            var reply = await payer.Money.GiveAsync(payee.Avatar.Id, Amount, "LibFopSLop gift check", token)
                .WaitAsync(TimeSpan.FromSeconds(30), token);
            if (reply.Success == false || reply.Transaction?.Amount != Amount)
            {
                throw new LiveCheckException("MoneyGiftReplyUnconfirmed");
            }

            // The peer's balance is the completion evidence; a sent or acknowledged transfer is not.
            string code = "MoneyGiftBalancesUnconfirmed";
            var payerAfter = payerBefore;
            var payeeAfter = payeeBefore;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                payerAfter = (await payer.Money.GetBalanceAsync(token)).Amount;
                payeeAfter = (await payee.Money.GetBalanceAsync(token)).Amount;
                if (payerAfter == payerBefore - Amount && payeeAfter == payeeBefore + Amount)
                {
                    code = "MoneyGiftBalancesConfirmed";
                    break;
                }

                await Task.Delay(1500, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "money-gift",
                code,
                amount = Amount,
                payerBefore,
                payerAfter,
                payeeBefore,
                payeeAfter,
                transactionId = reply.TransactionId,
            }));

            if (code != "MoneyGiftBalancesConfirmed")
            {
                throw new LiveCheckException(code);
            }
        }
    }
}

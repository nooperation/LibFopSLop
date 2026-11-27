using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectPayPriceChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var mine = await owner.Objects.GetPayPriceAsync(objectId, token);
            var peer = await observer.Objects.GetPayPriceAsync(objectId, token);
            if (mine.ObjectId != objectId || peer.ObjectId != objectId)
            {
                throw new LiveCheckException("PayPriceReplyWasForAnotherObject");
            }

            if (mine.DefaultPayPrice != peer.DefaultPayPrice || mine.PayButtons.SequenceEqual(peer.PayButtons) == false)
            {
                throw new LiveCheckException("PayPriceDisagreedBetweenBots");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-pay-price",
                code = "PayPriceReadByBothBots",
                objectId,
                defaultPayPrice = mine.DefaultPayPrice,
                payButtons = mine.PayButtons,
            }));
        }
    }
}

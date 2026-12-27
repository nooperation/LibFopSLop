using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CallingCardChecks
    {
        public static async Task RunAsync(SecondLifeClient offerer, SecondLifeClient recipient, CancellationToken token)
        {
            var skeleton = recipient.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            // LLFolderType::FT_CALLINGCARD folders include nested "Friends" and "All" views; the
            // acceptance target is the unique calling-card folder directly under the inventory root.
            var folder = skeleton.Folders.SingleOrDefault(item => item.PreferredType == 2 && item.ParentId == skeleton.RootId)
                ?? throw new LiveCheckException("CallingCardFolderMissing");
            var before = await recipient.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
            var existing = before.Items.Select(item => item.Id).ToHashSet();

            // An offer from somebody the recipient does not see is dropped, as in the viewer (process_offer_callingcard)
            for (var attempt = 0; attempt < 60 && recipient.Objects.FindObserved(offerer.Avatar.Id) is null; attempt++)
            {
                await Task.Delay(250, token);
            }

            using var offers = recipient.Subscribe<CallingCardOfferedEvent>();
            var transactionId = await offerer.CallingCards.OfferAsync(recipient.Avatar.Id, cancellationToken: token);
            CallingCardOfferedEvent? observed = null;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                try
                {
                    await using var reader = offers.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while (await reader.MoveNextAsync())
                    {
                        if (reader.Current.TransactionId == transactionId)
                        {
                            observed = reader.Current;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }
            }

            if (observed is null)
            {
                throw new LiveCheckException("CallingCardOfferNotReceived");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "calling-card",
                code = "CallingCardOfferReceived",
                sourceId = observed.SourceId,
                transactionId,
                folder = folder.Name,
            }));

            using var responses = offerer.Subscribe<CallingCardResponseEvent>();
            await recipient.CallingCards.AcceptAsync(transactionId, token);
            var responseCode = "AcceptResponseNotReceived";
            using (var responseDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                try
                {
                    await foreach (var response in responses.ReadAllAsync(responseDeadline.Token))
                    {
                        if (response.TransactionId == transactionId)
                        {
                            responseCode = response.Accepted ? "AcceptResponseObserved" : "UnexpectedDeclineResponse";
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "calling-card",
                code = responseCode,
                transactionId,
            }));

            // The accepted card must appear in the recipient's calling-card folder; nothing else may change.
            Guid? cardId = null;
            for (var attempt = 0; attempt < 20 && cardId is null; attempt++)
            {
                var after = await recipient.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
                cardId = after.Items.FirstOrDefault(item => existing.Contains(item.Id) == false)?.Id;
                if (cardId is null)
                {
                    await Task.Delay(1500, token);
                }
            }

            if (cardId is null)
            {
                throw new LiveCheckException("CallingCardNotInserted");
            }

            var details = await recipient.Inventory.FetchItemDetailsAsync(cardId.Value, cancellationToken: token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "calling-card",
                code = "CallingCardAcceptedAndInserted",
                card = cardId,
                cardName = details.Item.Name,
                creator = details.CreatorId,
                owner = details.OwnerId,
            }));

            // Remove only the card this check created.
            await recipient.Inventory.TrashItemAsync(cardId.Value, token);
            await recipient.Inventory.DeleteTrashedItemAsync(cardId.Value, token);
            var final = await recipient.Inventory.FetchFolderAsync(folder.Id, cancellationToken: token);
            if (final.Items.Any(item => item.Id == cardId.Value) == true)
            {
                throw new LiveCheckException("CallingCardCleanupUnconfirmed");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "calling-card", code = "OnlyNewCallingCardRemoved" }));
        }
    }
}

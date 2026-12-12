using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ParcelObjectOwnersChecks
    {
        /// <summary>Reads the current parcel's object-owner breakdown through ParcelObjectOwnersRequest/Reply.</summary>
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var parcel = await WaitForParcelAsync(client, TimeSpan.FromSeconds(25), token);
            using var pages = client.Subscribe<ParcelObjectOwnersReceivedEvent>();
            IReadOnlyList<ParcelObjectOwner> owners;
            try
            {
                owners = await client.Parcels.GetObjectOwnersAsync(parcel.LocalId, cancellationToken: token)
                    .WaitAsync(TimeSpan.FromSeconds(30), token);
            }
            catch (ParcelException error)
            {
                throw new LiveCheckException("ParcelObjectOwners:" + error.Code);
            }
            catch (TimeoutException)
            {
                throw new LiveCheckException("ParcelObjectOwnersTimeout");
            }

            // Multiple reply pages may follow the first; the viewer keeps appending until they stop.
            var pageCount = 1;
            var lateRows = 0;
            using (var tail = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            using (var tailStop = CancellationTokenSource.CreateLinkedTokenSource(token, tail.Token))
            {
                try
                {
                    await foreach (var page in pages.ReadAllAsync(tailStop.Token))
                    {
                        pageCount++;
                        lateRows += page.Owners.Count;
                    }
                }
                catch (OperationCanceledException) when (tail.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parcel-object-owners",
                // Live 2026-12-12: a Second Life sandbox answers with two empty pages for an agent who
                // does not own or manage the parcel, so the row format stays offline-covered.
                code = owners.Count > 0 ? "ReplyObserved" : "EmptyReplyForNonOwner",
                parcelLocalId = parcel.LocalId,
                ownerCount = owners.Count,
                objectCount = owners.Sum(owner => owner.Count),
                groupOwnedOwners = owners.Count(owner => owner.IsGroupOwned),
                pages = pageCount,
                latePageOwners = lateRows,
                owners = owners.Take(8).Select(owner => new
                {
                    ownerId = owner.OwnerId,
                    isGroupOwned = owner.IsGroupOwned,
                    count = owner.Count,
                    online = owner.Online,
                }),
            }));
        }

        private static async Task<SimParcelProperties> WaitForParcelAsync(SecondLifeClient client, TimeSpan window, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(window);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (client.Parcels.Current is not { } parcel)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), stop.Token);
                }

                return client.Parcels.Current!;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("CurrentParcelMissing");
            }
        }
    }
}

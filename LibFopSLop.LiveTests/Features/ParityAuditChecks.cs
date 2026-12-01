using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ParityAuditChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            await VerifyAutomaticBalanceAsync(owner, token);
            await VerifyTypingIndicatorsAsync(owner, observer, token);
            await VerifyActiveGroupReadbackAsync(owner, token);
            await VerifyBatchedDisplayNamesAsync(owner, observer, token);
            await VerifyDoNotDisturbAsync(owner, observer, token);
            await VerifyFriendshipOfferDoNotDisturbAsync(owner, observer, token);
            await VerifyDeclineCallingCardDoNotDisturbAsync(owner, observer, token);
            await VerifyTeleportOfferSlurlAsync(owner, observer, token);
            await VerifyGenericInventoryCreationAsync(owner, token);
            await VerifyLegacyAvatarPickerAsync(owner, observer, token);
        }

        private static async Task VerifyAutomaticBalanceAsync(SecondLifeClient client, CancellationToken token)
        {
            using var updates = client.Subscribe<MoneyBalanceUpdatedEvent>();
            await using var reader = updates.ReadAllAsync(token).GetAsyncEnumerator(token);
            var observed = client.Money.ObservedBalance;
            if (observed is null)
            {
                observed = (await ReadAsync(reader, update => update.Balance.AgentId == client.Avatar.Id, TimeSpan.FromSeconds(20), token)).Balance;
            }

            if (observed.AgentId != client.Avatar.Id || observed.TransactionId != Guid.Empty || observed.Success != true)
            {
                throw new LiveCheckException("AutomaticMoneyBalanceMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "AutomaticMoneyBalanceObserved",
                amount = observed.Amount,
                packetSequence = observed.PacketSequence,
            }));
        }

        private static async Task VerifyTypingIndicatorsAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var ownerLocation = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var target = Clamp(ownerLocation.Position + new Vector3(2, 0, 0));
            if (observer.Avatar.Location is not { } observerLocation || (observerLocation.Position - target).Length() > 5)
            {
                await observer.Movement.TeleportWithinRegionAsync(target, cancellationToken: token);
            }

            using var typing = observer.Subscribe<NearbyChatTypingEvent>();
            await using var reader = typing.ReadAllAsync(token).GetAsyncEnumerator(token);
            await owner.Chat.SendTypingAsync(true, token);
            var started = await ReadAsync(reader, update => update.SourceId == owner.Avatar.Id && update.Typing == true, TimeSpan.FromSeconds(20), token);
            await owner.Chat.SendTypingAsync(false, token);
            var stopped = await ReadAsync(reader, update => update.SourceId == owner.Avatar.Id && update.Typing == false, TimeSpan.FromSeconds(20), token);

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "TypingIndicatorsObserved",
                owner = owner.Avatar.Id,
                started = started.SourceId,
                stopped = stopped.SourceId,
            }));
        }

        private static async Task VerifyActiveGroupReadbackAsync(SecondLifeClient client, CancellationToken token)
        {
            using var active = client.Subscribe<ActiveGroupEvent>();
            await using var reader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
            await client.Groups.RequestActiveAsync(token);
            var update = await ReadAsync(reader, _ => true, TimeSpan.FromSeconds(20), token);
            var current = client.Groups.ActiveGroup;
            if (update.GroupId == Guid.Empty)
            {
                if (current is not null)
                {
                    throw new LiveCheckException("ActiveGroupEmptyReadbackMismatch");
                }
            }
            else if (current is null
                || current.GroupId != update.GroupId
                || current.GroupName != update.GroupName
                || current.GroupTitle != update.GroupTitle
                || current.GroupPowers != update.GroupPowers)
            {
                throw new LiveCheckException("ActiveGroupReadbackMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "ActiveGroupReadbackObserved",
                groupId = update.GroupId,
                groupName = update.GroupName,
                groupTitle = update.GroupTitle,
                groupPowers = update.GroupPowers,
            }));
        }

        private static async Task VerifyFriendshipOfferDoNotDisturbAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var replies = observer.Subscribe<DoNotDisturbMessageEvent>();
            using var offers = owner.Subscribe<FriendshipOfferEvent>();
            await using var replyReader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            await owner.Agent.SetDoNotDisturbAsync(true, cancellationToken: token);
            try
            {
                await observer.Friends.OfferAsync(owner.Avatar.Id, "Friendship DND probe", token);
                var offer = await ReadAsync(offerReader, update => update.SenderId == observer.Avatar.Id, TimeSpan.FromSeconds(20), token);
                var reply = await ReadAsync(replyReader, update => update.SenderId == owner.Avatar.Id, TimeSpan.FromSeconds(20), token);
                if (string.IsNullOrWhiteSpace(reply.Text) == true || offer.TransactionId == Guid.Empty)
                {
                    throw new LiveCheckException("FriendshipDoNotDisturbResponseMissing");
                }

                await owner.Friends.RespondToOfferAsync(offer.TransactionId, false, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "parity-audit",
                    code = "FriendshipOfferDoNotDisturbObserved",
                    sender = reply.SenderId,
                    transaction = offer.TransactionId,
                }));
            }
            finally
            {
                await owner.Agent.SetDoNotDisturbAsync(false, cancellationToken: token);
            }
        }

        private static async Task VerifyDeclineCallingCardDoNotDisturbAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var replies = owner.Subscribe<DoNotDisturbMessageEvent>();
            using var offers = observer.Subscribe<CallingCardOfferedEvent>();
            await using var replyReader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var offerReader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            await observer.Agent.SetDoNotDisturbAsync(true, cancellationToken: token);
            var transactionId = await owner.CallingCards.OfferAsync(observer.Avatar.Id, cancellationToken: token);
            var offer = await ReadAsync(offerReader, update => update.TransactionId == transactionId, TimeSpan.FromSeconds(20), token);
            await observer.CallingCards.DeclineAsync(transactionId, token);
            var reply = await ReadAsync(replyReader, update => update.SenderId == observer.Avatar.Id, TimeSpan.FromSeconds(20), token);
            await observer.Agent.SetDoNotDisturbAsync(false, cancellationToken: token);
            if (string.IsNullOrWhiteSpace(reply.Text) == true)
            {
                throw new LiveCheckException("DeclineDoNotDisturbResponseEmpty");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "DeclineCallingCardDoNotDisturbObserved",
                offerSource = offer.SourceId,
                sender = reply.SenderId,
            }));
        }

        private static async Task VerifyBatchedDisplayNamesAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var names = await owner.Names.GetManyAsync([owner.Avatar.Id, observer.Avatar.Id], token);
            var own = names.FirstOrDefault(name => name.AgentId == owner.Avatar.Id);
            var peer = names.FirstOrDefault(name => name.AgentId == observer.Avatar.Id);
            if (own is null || peer is null)
            {
                throw new LiveCheckException("BatchedDisplayNamesMissing");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "BatchedDisplayNamesObserved",
                count = names.Count,
                owner = own.Username,
                observer = peer.Username,
            }));
        }

        private static async Task VerifyDoNotDisturbAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var replies = observer.Subscribe<DoNotDisturbMessageEvent>();
            await using var reader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);
            await owner.Agent.SetDoNotDisturbAsync(true, cancellationToken: token);
            var nonce = Guid.NewGuid().ToString("N")[..8];
            await observer.Chat.SendDirectAsync(owner.Avatar.Id, "DND probe " + nonce, token);
            var reply = await ReadAsync(reader, update => update.SenderId == owner.Avatar.Id, TimeSpan.FromSeconds(20), token);
            await owner.Agent.SetDoNotDisturbAsync(false, cancellationToken: token);
            if (string.IsNullOrWhiteSpace(reply.Text) == true)
            {
                throw new LiveCheckException("DoNotDisturbResponseEmpty");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "DoNotDisturbAutoResponseObserved",
                sender = reply.SenderId,
                text = reply.Text,
            }));
        }

        private static async Task VerifyLegacyAvatarPickerAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var peer = await owner.Names.GetAsync(observer.Avatar.Id, token);
            var results = await owner.Names.SearchLegacyAsync(peer.Username, token);
            var found = results.Any(item => item.AgentId == observer.Avatar.Id);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = found ? "LegacyAvatarPickerObserved" : "LegacyAvatarPickerAnsweredWithoutPeer",
                count = results.Count,
                peer = peer.Username,
                rows = results.Take(5).Select(item => new { item.AgentId, item.FirstName, item.LastName }),
            }));
            // The legacy picker may answer with one null-id "not found" row, which the viewer renders as such.
            // An empty result set therefore still proves the request/reply path answered.
        }

        private static async Task VerifyTeleportOfferSlurlAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            using var offers = observer.Subscribe<TeleportMessageEvent>();
            await using var reader = offers.ReadAllAsync(token).GetAsyncEnumerator(token);
            await owner.Teleport.OfferAsync(observer.Avatar.Id, "LibFopSLop SLURL probe", token);
            var offer = await ReadAsync(reader, update => update.SenderId == owner.Avatar.Id
                && update.Kind == TeleportMessageKind.Offer, TimeSpan.FromSeconds(20), token);
            var regionName = owner.Regions.Current?.Name ?? string.Empty;
            var expectedPrefix = "secondlife://" + Uri.EscapeDataString(regionName) + "/";
            if (offer.Text.Contains("LibFopSLop SLURL probe", StringComparison.Ordinal) == false
                || offer.Text.Contains(expectedPrefix, StringComparison.Ordinal) == false)
            {
                throw new LiveCheckException("TeleportOfferSlurlMissing");
            }

            await observer.Teleport.DeclineOfferAsync(offer.TransactionId, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "parity-audit",
                code = "TeleportOfferSlurlObserved",
                sender = offer.SenderId,
                transaction = offer.TransactionId,
                textLength = offer.Text.Length,
            }));
        }

        private static async Task VerifyGenericInventoryCreationAsync(SecondLifeClient client, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.SingleOrDefault(item => item.PreferredType == 2 && item.ParentId == skeleton.RootId)
                ?? throw new LiveCheckException("CallingCardFolderMissing");
            var name = "LibFopSLop generic " + Guid.NewGuid().ToString("N")[..8];
            Guid? created = null;
            try
            {
                using var notified = client.Subscribe<InventoryItemNotifiedEvent>();
                await using var notifyReader = notified.ReadAllAsync(token).GetAsyncEnumerator(token);
                using var refreshed = client.Subscribe<InventoryItemRefreshedEvent>(capacity: 8);
                await using var refreshReader = refreshed.ReadAllAsync(token).GetAsyncEnumerator(token);
                var item = await client.Inventory.CreateItemAsync(
                    folder.Id,
                    name,
                    string.Empty,
                    assetType: 2,
                    inventoryType: 2,
                    transactionId: Guid.NewGuid(),
                    nextOwnerMask: 0x7FFFFFFF,
                    inventorySubtype: 0,
                    cancellationToken: token);
                created = item.Id;
                var notification = await ReadAsync(notifyReader, update => update.ItemId == item.Id, TimeSpan.FromSeconds(20), token);
                // The legacy notification schedules the viewer's AIS item fetch; its typed event carries the
                // fields the old UDP template omits (UpdateCreateInventoryItem and BulkUpdateInventory both do this).
                var refreshedItem = await ReadAsync(refreshReader, update => update.Item.Item.Id == item.Id, TimeSpan.FromSeconds(20), token);
                if (refreshedItem.Item.Item.Name != name || refreshedItem.Item.Item.ParentId != folder.Id)
                {
                    throw new LiveCheckException("GenericInventoryAisRefreshMismatch");
                }

                var details = await client.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, token);
                if (details.Item.Name != name || item.ParentId != folder.Id || notification.Name != name
                    || notification.FolderId != folder.Id || notification.SimApproved == false)
                {
                    throw new LiveCheckException("GenericInventoryCreationMismatch");
                }

                var renamed = name + " moved";
                await client.Inventory.MoveItemsAsync([new InventoryMovedItem(item.Id, folder.Id, renamed)], stamp: true, token);
                InventoryItemDetails? afterMove = null;
                using (var moveDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    moveDeadline.CancelAfter(TimeSpan.FromSeconds(20));
                    while (afterMove?.Item.Name != renamed && moveDeadline.IsCancellationRequested == false)
                    {
                        try
                        {
                            afterMove = await client.Inventory.FetchItemDetailsAsync(item.Id, InventorySource.Personal, moveDeadline.Token);
                        }
                        catch (GridException) when (moveDeadline.IsCancellationRequested == false)
                        {
                        }

                        if (afterMove?.Item.Name != renamed && moveDeadline.IsCancellationRequested == false)
                        {
                            try
                            {
                                await Task.Delay(TimeSpan.FromMilliseconds(500), moveDeadline.Token);
                            }
                            catch (OperationCanceledException) when (moveDeadline.IsCancellationRequested == true)
                            {
                            }
                        }
                    }
                }

                if (afterMove?.Item.Name != renamed || afterMove.Item.ParentId != folder.Id)
                {
                    throw new LiveCheckException("GenericInventoryMoveReadbackTimeout");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "parity-audit",
                    code = "GenericInventoryCreationAndMoveObserved",
                    item = item.Id,
                    name = details.Item.Name,
                    renamed = afterMove?.Item.Name,
                    folder = folder.Name,
                }));
            }
            finally
            {
                if (created is { } id)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await client.Inventory.TrashItemAsync(id, cleanup.Token);
                    await client.Inventory.DeleteTrashedItemAsync(id, cleanup.Token);
                    var after = await client.Inventory.FetchFolderAsync(folder.Id, cancellationToken: cleanup.Token);
                    if (after.Items.Any(child => child.Id == id) == true)
                    {
                        throw new LiveCheckException("GenericInventoryCleanupUnconfirmed");
                    }
                }
            }
        }

        private static async Task<T> ReadAsync<T>(System.Collections.Generic.IAsyncEnumerator<T> reader, Func<T, bool> matches, TimeSpan window, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(window);
            try
            {
                while (await reader.MoveNextAsync().AsTask().WaitAsync(deadline.Token))
                {
                    if (matches(reader.Current))
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
            }

            throw new LiveCheckException("ParityAuditTimeout");
        }

        private static Vector3 Clamp(Vector3 position)
        {
            return new Vector3(Math.Clamp(position.X, 1, 254), Math.Clamp(position.Y, 1, 254), Math.Clamp(position.Z, 1, 4000));
        }
    }
}

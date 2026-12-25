using LibFopSLop.Rlv;

namespace LibFopSLop.Client
{
    public sealed partial class RlvClient
    {
        /// <summary>The name prefix of a folder an object gives for the shared tree.</summary>
        internal const string GiveToRlvPrefix = "#RLV/~";

        /// <summary>At most this many path parts, <c>#RLV</c> included (<c>#RLV/a/b/~c</c>).</summary>
        private const int GiveToRlvMaximumDepth = 4;

        private const int AssetTypeCategory = 8;

        private readonly Dictionary<Guid, (string Name, string[] Path, Guid? FolderId)> _giveToRlvOffers = [];

        /// <summary>What to do with one answered give-to-<c>#RLV</c> offer.</summary>
        internal sealed record GiveToRlvOffer(string OfferedName, string[] Path, Guid? Destination, HashSet<Guid> ExistingFolders)
        {
            /// <summary>A resident's offer: the folder is delivered already and nothing is reported to scripts.</summary>
            public Guid? DeliveredFolderId { get; init; }
        }

        /// <summary>
        /// The folder name and its path parts when an object offer is a give-to-<c>#RLV</c> folder. Object offers
        /// read <c>'name'  ( slurl )</c>, a resident's is the bare name; the name must be <c>#RLV/~...</c> with two to
        /// four parts.
        /// </summary>
        internal static bool TryParseGiveToRlvOffer(InventoryOfferEvent offer, out string name, out string[] path)
        {
            name = string.Empty;
            path = [];
            if (offer.Source == InventoryOfferSource.Resident && offer.AssetType == AssetTypeCategory
                && offer.Text.StartsWith(GiveToRlvPrefix, StringComparison.Ordinal))
            {
                return TryParsePath(offer.Text, out name, out path);
            }

            if (offer.Source != InventoryOfferSource.Object || offer.AssetType != AssetTypeCategory
                || offer.Text.Length < 2 || offer.Text[0] != '\''
                || string.CompareOrdinal(offer.Text, 1, GiveToRlvPrefix, 0, GiveToRlvPrefix.Length) != 0)
            {
                return false;
            }

            var end = offer.Text.IndexOf("'  (", 1, StringComparison.Ordinal);
            if (end < 0)
            {
                end = offer.Text.IndexOf('\'', 1);
            }

            if (end <= 1)
            {
                return false;
            }

            return TryParsePath(offer.Text[1..end], out name, out path);
        }

        private static bool TryParsePath(string text, out string name, out string[] path)
        {
            name = text;
            path = name.Split('/');
            return path.Length >= 2 && path.Length <= GiveToRlvMaximumDepth && path.All(part => part.Length != 0);
        }

        private async Task PumpInventoryOffersAsync(CancellationToken token)
        {
            while (token.IsCancellationRequested == false)
            {
                try
                {
                    using var subscription = _client.Subscribe<InventoryOfferEvent>(64).BufferOnOverflow();
                    await foreach (var offer in subscription.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        if (TryParseGiveToRlvOffer(offer, out var name, out var path) == false)
                        {
                            continue;
                        }

                        lock (_gate)
                        {
                            if (_giveToRlvOffers.Count >= 64)
                            {
                                _giveToRlvOffers.Clear();
                            }

                            _giveToRlvOffers[offer.TransactionId] = (name, path, offer.Source == InventoryOfferSource.Resident ? offer.ItemId : null);
                        }
                    }

                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("givetorlv", exception);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Called before an inventory offer is answered. For a give-to-<c>#RLV</c> offer the user accepted, the answer
        /// names the shared root as the destination, as the reference does; returns null for any other offer.
        /// </summary>
        internal async Task<GiveToRlvOffer?> PrepareOfferResponseAsync(ClientSession session, Guid transactionId, Guid? destination, CancellationToken token)
        {
            (string Name, string[] Path, Guid? FolderId) offer;
            lock (_gate)
            {
                if (_giveToRlvOffers.Remove(transactionId, out offer) == false)
                {
                    return null;
                }
            }

            if (Enabled == false)
            {
                return null;
            }

            if (offer.FolderId is { } deliveredId)
            {
                return destination is null || Service.Settings.ForbidGiveToRlv == true
                    ? null
                    : new GiveToRlvOffer(offer.Name, offer.Path, destination, []) { DeliveredFolderId = deliveredId };
            }

            // Give-to-#RLV forbidden: the folder goes where any offer goes and the object hears accepted_in_inv
            // (llviewermessage.cpp:2283)
            if (Service.Settings.ForbidGiveToRlv == true)
            {
                if (destination is not null)
                {
                    _ = ReportOfferQuietlyAsync("accepted_in_inv", offer.Name);
                }

                return null;
            }

            if (destination is null)
            {
                return new GiveToRlvOffer(offer.Name, offer.Path, null, []);
            }

            var root = await FindSharedFolderAsync(session, token).ConfigureAwait(false);
            var parent = root != Guid.Empty ? root : destination.Value;
            var contents = await session.FetchInventoryFolderAsync(parent, InventorySource.Personal, token).ConfigureAwait(false);
            return new GiveToRlvOffer(offer.Name, offer.Path, parent, contents.Folders.Select(folder => folder.Id).ToHashSet());
        }

        /// <summary>After the answer went out: report a decline, or move the delivered folder to its place under <c>#RLV</c>.</summary>
        internal void CompleteOfferResponse(ClientSession session, GiveToRlvOffer offer)
        {
            if (offer.Destination is null)
            {
                _ = ReportOfferQuietlyAsync("declined", offer.OfferedName);
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await PlaceOfferedFolderAsync(session, offer).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    ActionFailed?.Invoke("givetorlv", exception);
                }
            });
        }

        private async Task ReportOfferQuietlyAsync(string outcome, string folder)
        {
            try
            {
                await Service.ReportInventoryOffer(outcome, folder).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                ActionFailed?.Invoke("givetorlv", exception);
            }
        }

        /// <summary>
        /// Waits for the offered folder to arrive (named <c>#RLV/~name</c>), makes the path's folders under the shared
        /// root, moves the folder there and renames it to the last part, then sends <c>accepted_in_rlv</c>.
        /// </summary>
        private async Task PlaceOfferedFolderAsync(ClientSession session, GiveToRlvOffer offer)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token = timeout.Token;
            var parent = offer.Destination!.Value;

            InventoryFolder? delivered = null;
            if (offer.DeliveredFolderId is { } deliveredId)
            {
                delivered = (await session.FetchInventoryFolderAsync(deliveredId, InventorySource.Personal, token).ConfigureAwait(false)).Folder;
            }

            for (var attempt = 0; attempt < 30 && delivered is null; attempt++)
            {
                if (attempt != 0)
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }

                var contents = await session.FetchInventoryFolderAsync(parent, InventorySource.Personal, token).ConfigureAwait(false);
                var arrived = contents.Folders.Where(folder => offer.ExistingFolders.Contains(folder.Id) == false).ToList();
                delivered = arrived.FirstOrDefault(folder => string.Equals(folder.Name, offer.OfferedName, StringComparison.Ordinal))
                    ?? (arrived.Count == 1 ? arrived[0] : null);
            }

            if (delivered is null)
            {
                throw new TimeoutException($"The offered folder \"{offer.OfferedName}\" did not arrive.");
            }

            var target = await FindSharedFolderAsync(session, token).ConfigureAwait(false);
            if (target == Guid.Empty)
            {
                var inventoryRoot = session.GetInventorySkeleton(InventorySource.Personal)?.RootId
                    ?? throw new InvalidOperationException("The inventory root is not known.");
                target = (await session.CreateInventoryFolderAsync(inventoryRoot, RlvInventoryMapBuilder.SharedFolderName, token).ConfigureAwait(false)).Id;
                ForgetSharedTree();
            }

            // The parts between #RLV and the folder's own name are folders under the shared root, made when missing
            foreach (var part in offer.Path.Skip(1).SkipLast(1))
            {
                var children = await session.FetchInventoryFolderAsync(target, InventorySource.Personal, token).ConfigureAwait(false);
                var existing = children.Folders.FirstOrDefault(folder => string.Equals(folder.Name, part, StringComparison.OrdinalIgnoreCase));
                target = existing?.Id ?? (await session.CreateInventoryFolderAsync(target, part, token).ConfigureAwait(false)).Id;
            }

            if (delivered.ParentId != target)
            {
                await session.MoveInventoryFoldersAsync([(delivered.Id, target)], true, token).ConfigureAwait(false);
            }

            var leaf = offer.Path[^1];
            if (string.Equals(delivered.Name, leaf, StringComparison.Ordinal) == false)
            {
                await session.RenameInventoryFolderAsync(delivered.Id, leaf, token).ConfigureAwait(false);
            }

            ForgetSharedTree();
            if (offer.DeliveredFolderId is not null)
            {
                return;
            }

            await Service.ReportInventoryOffer("accepted_in_rlv", string.Join("/", offer.Path.Skip(1)), token).ConfigureAwait(false);
        }

        private void ForgetSharedTree()
        {
            lock (_gate)
            {
                _sharedTreeAt = 0;
                _sharedFolderScanAt = 0;
            }
        }
    }
}

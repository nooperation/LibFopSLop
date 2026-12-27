using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Answers to offered items. What is accepted goes to the folder of its type, as in the official viewer. A resident's
    /// item is delivered with the offer; one from an object or a group notice arrives after the answer, so it is waited for.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private const int TextureAsset = 0;
        private const int SoundAsset = 1;
        private const int LandmarkAsset = 3;
        private const int NotecardAsset = 7;
        private const int FolderAsset = 8;
        private const int ScriptAsset = 10;
        private const int AnimationAsset = 20;

        private static readonly TimeSpan OfferedItemWait = TimeSpan.FromSeconds(30);

        private readonly List<ExpectedItem> _expectedItems = [];
        private readonly HashSet<Guid> _answeredInventoryOffers = [];
        private readonly OpenedItemLimit _openedItems = new();

        /// <summary>An accepted item is to be opened.</summary>
        public event EventHandler<InventoryItemOpenRequest>? AcceptedItemOpenRequested;

        /// <summary>What an accepted offer from an object or notice will bring.</summary>
        internal sealed record ExpectedItem(InventoryOfferEvent Offer, Guid FolderId, bool Open, DateTimeOffset Until);

        /// <summary>At most five items open by themselves in ten seconds (check_offer_throttle, llviewermessage.cpp:1183).</summary>
        internal sealed class OpenedItemLimit
        {
            private const int Largest = 5;
            private static readonly TimeSpan s_period = TimeSpan.FromSeconds(10);
            private DateTimeOffset _started;
            private int _count;

            public bool TryTake(DateTimeOffset now)
            {
                if (now - _started >= s_period)
                {
                    _started = now;
                    _count = 0;
                }

                if (_count >= Largest)
                {
                    return false;
                }

                _count++;
                return true;
            }
        }

        /// <summary>The types that have something to look at (check_asset_previewable, llviewermessage.cpp:1251).</summary>
        internal static bool CanOpenOffered(int assetType) =>
            assetType is TextureAsset or SoundAsset or LandmarkAsset or NotecardAsset or ScriptAsset or AnimationAsset;

        /// <summary>"A notecard. It goes to the folder Notecards."</summary>
        public string DescribeOffered(InventoryOfferEvent offer)
        {
            var kind = offer.AssetType == FolderAsset ? "Folder" : InventoryText.AssetKind(offer.AssetType, null);
            return _session.Client?.Inventory.FindFolderForType(offer.AssetType) is { } folder
                ? $"{kind}. Accepting puts it in the folder {folder.Name}."
                : $"{kind}.";
        }

        /// <summary>AutoAcceptNewInventory (inventory_offer_handler, llimprocessing.cpp:190): notecards, landmarks and textures.</summary>
        private bool AutoAccepts(InventoryOfferEvent offer) =>
            _settings.AutoAcceptInventoryOffers == true && offer.AssetType is NotecardAsset or LandmarkAsset or TextureAsset;

        public async Task RespondToInventoryOfferAsync(InventoryOfferEvent offer, bool accept, bool open = false)
        {
            var client = _session.Client;
            if (client is null)
            {
                return;
            }

            ExpectedItem? expected = null;
            try
            {
                var folder = accept == true ? client.Inventory.FindFolderForType(offer.AssetType) : null;
                if (accept == true && folder is null)
                {
                    throw new InvalidOperationException("The inventory root is not available yet.");
                }

                if (accept == true && offer.Source != InventoryOfferSource.Resident && offer.AssetType != FolderAsset)
                {
                    // Listed before the answer goes out, since the item can be there before the answer is acknowledged
                    expected = new ExpectedItem(offer, folder!.Id, open, TrueTime.UtcNow + OfferedItemWait);
                    _expectedItems.Add(expected);
                }

                if (offer.Source == InventoryOfferSource.Resident)
                {
                    _answeredInventoryOffers.Add(offer.TransactionId);
                }

                await client.Inventory.RespondToOfferAsync(offer.TransactionId, folder?.Id, _sessionLifetime.Token).ConfigureAwait(true);
                _pendingInventoryOffers.Remove(offer.TransactionId);
                if (accept == false)
                {
                    AddSystemMessage($"Declined the inventory offer from {offer.SenderName}.", ChatMessageKind.Notice);
                    return;
                }

                Announcer.Announce($"Accepted the inventory offer from {offer.SenderName}.", AnnouncementPriority.Polite);
                if (offer.Source == InventoryOfferSource.Resident && offer.ItemId is { } itemId && offer.AssetType != FolderAsset)
                {
                    ReportAccepted(offer, itemId, offer.Text, folder!.Name, open);
                }
                else if (offer.AssetType == FolderAsset)
                {
                    AddSystemMessage($"Accepted the inventory offer from {offer.SenderName}.", ChatMessageKind.Notice);
                }
            }
            catch (Exception exception)
            {
                _answeredInventoryOffers.Remove(offer.TransactionId);
                if (expected is not null)
                {
                    _expectedItems.Remove(expected);
                }

                ReportError(exception);
            }
        }

        /// <summary>The accepted item an arrival belongs to: same type and folder, and the one that names it when several wait.</summary>
        internal static ExpectedItem? MatchExpected(IReadOnlyList<ExpectedItem> waiting, InventoryItemNotifiedEvent arrived, DateTimeOffset now)
        {
            var possible = waiting
                .Where(item => item.Until >= now && item.FolderId == arrived.FolderId && item.Offer.AssetType == arrived.AssetType)
                .ToArray();
            return possible.FirstOrDefault(item => arrived.Name.Length > 0 && item.Offer.Text.Contains(arrived.Name, StringComparison.Ordinal))
                ?? (possible.Length == 1 ? possible[0] : null);
        }

        private void NoteAcceptedArrival(InventoryItemNotifiedEvent arrived)
        {
            if (_expectedItems.Count == 0)
            {
                return;
            }

            var now = TrueTime.UtcNow;
            if (MatchExpected(_expectedItems, arrived, now) is { } expected)
            {
                _expectedItems.Remove(expected);
                var folder = _session.Client?.Inventory.GetSkeleton()?.Folders.FirstOrDefault(item => item.Id == arrived.FolderId)?.Name ?? "Inventory";
                ReportAccepted(expected.Offer, arrived.ItemId, arrived.Name, folder, expected.Open);
            }

            _expectedItems.RemoveAll(item => item.Until < now);
        }

        private void ReportAccepted(InventoryOfferEvent offer, Guid itemId, string name, string folder, bool open)
        {
            var shown = string.IsNullOrWhiteSpace(name) ? InventoryText.AssetKind(offer.AssetType, null) : name.Trim();
            AddSystemMessage(
                $"secondlife:///app/inventory/{itemId:D}/select?name={Uri.EscapeDataString(shown)} from {offer.SenderName} is in the folder {folder}.",
                ChatMessageKind.Notice);
            DiagnosticsHub.Record("inventory-accepted", "Offered item accepted.", new { itemId, name = shown, folder, open, source = offer.Source.ToString() });
            if (open == true && CanOpenOffered(offer.AssetType) == true)
            {
                AcceptedItemOpenRequested?.Invoke(this, new InventoryItemOpenRequest(itemId, shown, InventorySource.Personal, null, offer.AssetType, null));
            }
        }
    }
}

using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>Wearable rows arrived while the caller had requested the viewer's wear-new-clothing behavior.</summary>
    public sealed record WearNewClothingArrivedEvent(IReadOnlyList<Guid> ItemIds) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const sbyte WearableInventoryType = 18;
        private readonly Lock _wearNewClothingGate = new();
        private int _wearNewClothingRequested;
        private Guid _wearNewClothingTransactionId;

        /// <summary>
        /// Arms the viewer's LLInventoryState::sWearNewClothing flag: the next bulk inventory update records its
        /// transaction id and every wearable row in that transaction is added to the outfit; a single
        /// UpdateCreateInventoryItem consumes the flag when it carries wearables (llinventorymodel.cpp:297-308,
        /// 4545-4561; llfloaterbuycontents.cpp:276-280).
        /// </summary>
        public void RequestWearNewClothingOnNextInventoryUpdate()
        {
            lock (_wearNewClothingGate)
            {
                _wearNewClothingRequested = 1;
            }
        }

        private void ObserveWearNewClothing(bool bulk, InventoryCopyBatch batch)
        {
            Guid[] wearables;
            lock (_wearNewClothingGate)
            {
                if (bulk == true)
                {
                    if (_wearNewClothingRequested != 0)
                    {
                        // The incoming inventory can span several packets; record the purchase transaction and
                        // wear every wearable row that shares it.
                        _wearNewClothingTransactionId = batch.TransactionId;
                        _wearNewClothingRequested = 0;
                    }

                    if (batch.TransactionId == Guid.Empty || batch.TransactionId != _wearNewClothingTransactionId)
                    {
                        return;
                    }
                }
                else
                {
                    if (_wearNewClothingRequested == 0)
                    {
                        return;
                    }
                }

                wearables = batch.Items.Where(item => item.InventoryType == WearableInventoryType)
                    .Select(item => item.ItemId).Distinct().ToArray();
                if (bulk == false)
                {
                    if (wearables.Length == 0)
                    {
                        return;
                    }

                    _wearNewClothingRequested = 0;
                }
            }

            if (wearables.Length == 0)
            {
                return;
            }

            _events.TryWrite(new WearNewClothingArrivedEvent(wearables));
            _ = WearNewClothingAsync(wearables);
        }

        /// <summary>Asked before new clothing is put on by itself; RLV locks may keep it off.</summary>
        internal Func<Guid, CancellationToken, Task<bool>>? WearNewClothingPermitted { get; set; }

        private async Task WearNewClothingAsync(IReadOnlyList<Guid> itemIds)
        {
            foreach (var itemId in itemIds)
            {
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    try
                    {
                        if (WearNewClothingPermitted is { } permitted && await permitted(itemId, _stopToken).ConfigureAwait(false) == false)
                        {
                            break;
                        }

                        // The AIS row can trail the UDP notification; the viewer has the item locally already.
                        await AddOutfitItemAsync(itemId, replace: true, _stopToken).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception error) when (error is GridException or ObjectException or InvalidOperationException)
                    {
                        if (attempt == 9)
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500), _services.Time, _stopToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
    }
}

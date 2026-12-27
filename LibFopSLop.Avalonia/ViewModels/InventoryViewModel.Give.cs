using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// "Give to…": items and folders for one or several residents, picked from a list (the official Share,
    /// llavataractions.cpp:954-1110). What cannot be copied leaves the inventory, so it is named in the question and goes to
    /// one person only (LLGiveInventory, llgiveinventory.cpp:181-310).
    /// </summary>
    public sealed partial class InventoryViewModel
    {
        /// <summary>More than this at once is better given as a folder.</summary>
        internal const int MostGiftsAtOnce = 10;

        /// <summary>The rows a gift would take: the selection when the row is part of it. Empty when one of them cannot be given.</summary>
        internal IReadOnlyList<InventoryTreeNodeViewModel> RowsToGive()
        {
            if (SelectedNode is not { } node)
            {
                return [];
            }

            var set = SelectedSet;
            IReadOnlyList<InventoryTreeNodeViewModel> rows = set.Count > 1 && set.Contains(node) ? set : [node];
            return CanGive(rows) ? rows : [];
        }

        internal static bool CanGive(IReadOnlyList<InventoryTreeNodeViewModel> rows) =>
            rows.Count is > 0 and <= MostGiftsAtOnce
            && rows.All(static row => InventoryWorldDrop.Plan([row], WorldDropTargetKind.Avatar, null, default).CanDrop);

        /// <summary>Whether the item can be given; what is worn cannot (<see cref="RefreshOutfitAsync"/> comes first).</summary>
        internal bool CanGiveItem(InventoryItem item) => InventoryGifts.CanGive(item, WornItemIds());

        internal Task<bool> GiveItemsAsync(IReadOnlyList<InventoryItem> items, Guid agentId, string name)
        {
            var rows = items.Select(item => InventoryTreeNodeViewModel.ItemNode(this, item, InventorySource.Personal, isLink: false, Guid.Empty)).ToArray();
            return GiveAsync(rows, [(agentId, name)]);
        }

        private async Task OfferSelectedAsync()
        {
            var rows = RowsToGive();
            if (rows.Count == 0 || _owner.PickResidentsAsync is not { } pick)
            {
                return;
            }

            var what = rows.Count == 1 ? rows[0].Name : $"{rows.Count} items";
            var picker = _owner.CreateResidentPicker(new ResidentPickerRequest($"Give {what}", "Choose who gets it. You are asked once more before anything is sent.", "Give")
            {
                Maximum = rows.Any(static row => row.Item is { } item && InventoryGifts.LeavesInventory(item)) ? 1 : MostGiftsAtOnce,
            });
            if (await pick(picker).ConfigureAwait(true) is { Residents.Count: > 0 } picked)
            {
                await GiveAsync(rows, picked.Residents.Select(static person => (person.AgentId, person.Name)).ToArray()).ConfigureAwait(true);
            }
        }

        /// <summary>Asks and gives. False when nothing was sent; <see cref="Status"/> says what became of it.</summary>
        internal async Task<bool> GiveAsync(IReadOnlyList<InventoryTreeNodeViewModel> rows, IReadOnlyList<(Guid Id, string Name)> people)
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm || people.Count == 0 || CanGive(rows) == false)
            {
                return false;
            }

            try
            {
                var losses = await FindLossesAsync(client, rows).ConfigureAwait(true);
                if (losses.Count > 0 && people.Count > 1)
                {
                    SayGift($"{losses[0]} cannot be copied, so only one person can have it. Nothing was sent.", AnnouncementPriority.Assertive);
                    return false;
                }

                if (await confirm("Give items", GiftQuestion(rows.Select(static row => row.IsFolder ? $"{row.Name} (folder)" : row.Name).ToArray(), people.Select(static person => person.Name).ToArray(), losses)).ConfigureAwait(true) == false)
                {
                    return false;
                }

                var sent = 0;
                var problems = new List<string>();
                foreach (var (id, name) in people)
                {
                    if (_owner.ActiveRlv?.CanShare(id) == false)
                    {
                        problems.Add($"{name}: not allowed by an RLV restriction.");
                        continue;
                    }

                    foreach (var row in rows)
                    {
                        try
                        {
                            await SendGiftAsync(client, row, id, losses.Count > 0).ConfigureAwait(true);
                            sent++;
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            problems.Add($"{row.Name} for {name}: {ErrorText.Describe(exception)}");
                        }
                    }
                }

                var done = sent == 0 ? "Nothing was sent."
                    : $"Offered {(rows.Count == 1 ? rows[0].Name : $"{rows.Count} items")} to {Together(people.Select(static person => person.Name).ToArray())}.";
                SayGift(problems.Count == 0 ? done : $"{done} {string.Join(" ", problems)}", problems.Count == 0 ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
                DiagnosticsHub.Record("inventory-gift", "Items offered.", new { people = people.Select(static person => person.Id).ToArray(), items = rows.Select(static row => row.Name).ToArray(), sent, losses, problems });
                return sent > 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                return false;
            }
        }

        /// <summary>ShareItemsConfirmation with CannotCopyWarning in one question (notifications.xml).</summary>
        internal static string GiftQuestion(IReadOnlyList<string> what, IReadOnlyList<string> people, IReadOnlyList<string> losses)
        {
            var text = $"Give this to {Together(people)}?{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, what)}";
            return losses.Count == 0
                ? text
                : $"{text}{Environment.NewLine}{Environment.NewLine}{LossWarning(losses)}";
        }

        private static string LossWarning(IReadOnlyList<string> losses)
        {
            const int shown = 5;
            var names = losses.Count > shown ? $"{string.Join(", ", losses.Take(shown))} and {losses.Count - shown} more" : Together(losses);
            return $"You cannot copy {names}. {(losses.Count == 1 ? "It leaves" : "They leave")} your inventory.";
        }

        private static string Together(IReadOnlyList<string> names) =>
            names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

        /// <summary>The names of what the giver would no longer have, also inside folders.</summary>
        private async Task<IReadOnlyList<string>> FindLossesAsync(SecondLifeClient client, IReadOnlyList<InventoryTreeNodeViewModel> rows)
        {
            var losses = new List<string>();
            foreach (var row in rows)
            {
                if (row.Item is { } item)
                {
                    if (InventoryGifts.LeavesInventory(item))
                    {
                        losses.Add(row.Name);
                    }

                    continue;
                }

                var worn = WornItemIds();
                var contents = await client.Inventory.FetchFolderAsync(row.Id, InventorySource.Personal, 50, _owner.SessionToken).ConfigureAwait(true);
                losses.AddRange(contents.Items.Where(inside => InventoryGifts.CanGive(inside, worn) && InventoryGifts.LeavesInventory(inside)).Select(static inside => inside.Name));
            }

            return losses;
        }

        /// <summary>A gift dropped on an avatar in the world asks only about what cannot be copied (LLGiveInventory::doGiveInventoryItem).</summary>
        private async Task GiveDroppedAsync(SecondLifeClient client, InventoryTreeNodeViewModel row, Guid agentId)
        {
            var losses = await FindLossesAsync(client, [row]).ConfigureAwait(true);
            if (losses.Count > 0 && (_owner.ConfirmAsync is not { } confirm
                || await confirm("Give items", $"{LossWarning(losses)} Give {(losses.Count == 1 ? "it" : "them")} away?").ConfigureAwait(true) == false))
            {
                Status = $"{row.Name} was not offered.";
                return;
            }

            await SendGiftAsync(client, row, agentId, losses.Count > 0).ConfigureAwait(true);
            SayGift($"Offered {row.Name}.", AnnouncementPriority.Polite);
        }

        private async Task SendGiftAsync(SecondLifeClient client, InventoryTreeNodeViewModel row, Guid agentId, bool giveAway)
        {
            _ = row.IsFolder
                ? await client.Inventory.OfferFolderAsync(agentId, row.Id, WornItemIds(), giveAway, _owner.SessionToken).ConfigureAwait(true)
                : await client.Inventory.OfferItemAsync(agentId, row.TargetId, giveAway, _owner.SessionToken).ConfigureAwait(true);
            // VEFFECT giveInventory (llgiveinventory.cpp:411-416): a 1 s beam to the recipient when in view.
            if (_owner.RenderScene.TryGetObject(agentId, out var recipient) && recipient is not null)
            {
                _owner.BroadcastSpiralEffect(SimMessages.ViewerEffectBeam, _owner.SelfId, agentId, null, 1f, "give-inventory");
            }

            _owner.NoteGift(agentId, row.Name, row.IsFolder);
        }

        private void SayGift(string text, AnnouncementPriority priority)
        {
            Status = text;
            _owner.Announcer.Announce(text, priority);
        }
    }
}

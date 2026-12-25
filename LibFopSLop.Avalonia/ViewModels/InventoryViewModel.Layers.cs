using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Which of several shirts, tattoos and so on lies over which (LLAppearanceMgr::moveWearable, llappearancemgr.cpp:4268).</summary>
    public sealed partial class InventoryViewModel
    {
        public AsyncRelayCommand MoveLayerOutCommand { get; }
        public AsyncRelayCommand MoveLayerInCommand { get; }

        private bool CanMoveLayer(int by)
        {
            return IsOutfitBusy == false && SelectedOutfitEntry?.Layer is { } layer && layer.Index + by >= 0 && layer.Index + by < layer.Count;
        }

        private async Task MoveLayerAsync(int by)
        {
            if (_owner.Client is not { } client || SelectedOutfitEntry is not { Layer: { } layer } entry || CanMoveLayer(by) == false)
            {
                return;
            }

            IsOutfitBusy = true;
            try
            {
                var result = await client.Appearance.MoveClothingLayerAsync(entry.LinkId, layer.Index + by, _owner.SessionToken).ConfigureAwait(true);
                await ApplyOutfitWithResolutionAsync(result.CurrentOutfit).ConfigureAwait(true);
                var now = CurrentOutfit.FirstOrDefault(worn => worn.ItemId == entry.ItemId);
                Status = $"{entry.Name}: {now?.WornDetail}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("outfits", "Clothing layer moved.", new { item = entry.ItemId, from = layer.Index, to = now?.Layer?.Index, layer.Count });
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsOutfitBusy = false;
            }
        }

        /// <summary>What is worn, in the order of the official outfit editor: attachments, clothing from the outside in, body parts, the rest.</summary>
        internal static IReadOnlyList<OutfitEntryViewModel> ArrangeOutfit(IEnumerable<OutfitEntryViewModel> entries)
        {
            return entries
                .OrderBy(static entry => entry switch
                {
                    { IsAttachment: true } => 0,
                    { IsClothing: true } => 1,
                    { IsBodyPart: true } => 2,
                    { IsGesture: true } => 3,
                    _ => 4,
                })
                .ThenBy(static entry => entry.Layer?.WearableType ?? 0)
                .ThenByDescending(static entry => entry.Layer?.Index ?? 0)
                .ThenBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
    }
}

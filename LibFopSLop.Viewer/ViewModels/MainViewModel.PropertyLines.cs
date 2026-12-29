using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        private ParcelOverlaySnapshot? _renderParcelOverlay;
        private long _renderParcelOverlayRevision = -1;

        /// <summary>The current region's decoded ParcelOverlay, used by the property-line renderer.</summary>
        public ParcelOverlaySnapshot? RenderParcelOverlay => _renderParcelOverlay;

        /// <summary>Raised when the decoded overlay changes or is cleared on a region switch.</summary>
        public event EventHandler? RenderParcelOverlayChanged;

        private void HandleParcelOverlayUpdated(ParcelOverlayUpdatedEvent updated)
        {
            RefreshRenderParcelOverlay(updated.RegionHandle);
        }

        /// <summary>
        /// Pulls the current region's decoded overlay (the library clones one on demand) and publishes
        /// it only when its revision changed, so ParcelOverlay's four chunks do not rebuild the
        /// property-line geometry repeatedly.
        /// </summary>
        private void RefreshRenderParcelOverlay(ulong regionHandle)
        {
            if (regionHandle == 0 || (_renderRegionHandle != 0 && regionHandle != _renderRegionHandle))
            {
                return;
            }

            var overlay = Client?.Parcels.GetOverlay(regionHandle);
            if (overlay is null)
            {
                ResetRenderParcelOverlay();
                return;
            }

            if (_renderParcelOverlayRevision == overlay.Revision && _renderParcelOverlay is not null)
            {
                return;
            }

            _renderParcelOverlay = overlay;
            _renderParcelOverlayRevision = overlay.Revision;
            RenderParcelOverlayChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ResetRenderParcelOverlay()
        {
            if (_renderParcelOverlay is null && _renderParcelOverlayRevision < 0)
            {
                return;
            }

            _renderParcelOverlay = null;
            _renderParcelOverlayRevision = -1;
            RenderParcelOverlayChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

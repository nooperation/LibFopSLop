namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>Inventory notifications are coalesced; the inventory browser refreshes lazily.</summary>
        private void HandleInventoryNotification()
        {
            InventoryVersion++;
        }

        public int InventoryVersion { get; private set; }
    }
}

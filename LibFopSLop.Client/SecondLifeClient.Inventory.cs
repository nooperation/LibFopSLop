using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed partial class SecondLifeClient
    {
        /// <summary>Returns login folder metadata, not fetched contents, or null if the grid did not supply it.</summary>
        public InventorySkeleton? GetInventorySkeleton(InventorySource source = InventorySource.Personal) => GetConnectedSession().GetInventorySkeleton(source);

        public Task<InventoryContents> FetchInventoryFolderAsync(Guid folderId, InventorySource source = InventorySource.Personal, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            return GetConnectedSession().FetchInventoryFolderAsync(folderId, source, cancellationToken);
        }

        public Task<InventoryContents> FetchCurrentOutfitAsync(CancellationToken cancellationToken = default) => GetConnectedSession().FetchCurrentOutfitAsync(cancellationToken);

        /// <summary>Creates an ordinary personal folder. After an ambiguous failure, fetch the parent before retrying.</summary>
        public Task<InventoryFolder> CreateInventoryFolderAsync(Guid parentId, string name, CancellationToken cancellationToken = default)
        {
            if (parentId == Guid.Empty)
            {
                throw new ArgumentException("A parent folder ID is required.", nameof(parentId));
            }

            ValidateInventoryName(name);
            return GetConnectedSession().CreateInventoryFolderAsync(parentId, name, cancellationToken);
        }

        /// <summary>Renames an ordinary personal folder and returns its refreshed metadata. System and outfit folders are protected.</summary>
        public Task<InventoryFolder> RenameInventoryFolderAsync(Guid folderId, string name, CancellationToken cancellationToken = default)
        {
            if (folderId == Guid.Empty)
            {
                throw new ArgumentException("A folder ID is required.", nameof(folderId));
            }

            ValidateInventoryName(name);
            return GetConnectedSession().RenameInventoryFolderAsync(folderId, name, cancellationToken);
        }

        private static void ValidateInventoryName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Contains('|') || name.Any(char.IsControl) || System.Text.Encoding.UTF8.GetByteCount(name) > 63)
            {
                throw new ArgumentException("Use an inventory name of up to 63 UTF-8 bytes, without pipes or control characters.", nameof(name));
            }
        }
    }

    public enum OutfitInitializationStage
    {
        Unavailable,
        AvatarNotObserved,
        CurrentOutfitFetchFailed,
        CurrentOutfitEmpty,
        BakeFailed,
        BakeRejected,
        VersionMismatch,
        BakeAccepted,
        SimulatorConfirmed,
        SimulatorConfirmationTimedOut,
    }

    public sealed record OutfitInitializationEvent(OutfitInitializationStage Stage, int? CofVersion = null, GridErrorCode? ErrorCode = null) : ClientEvent;
}

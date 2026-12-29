using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class InventoryViewModel
    {
        /// <summary>Replaces every link to one item with a link to another (see <see cref="InventoryLinkReplacer"/>).</summary>
        public async Task<LinkReplaceResult> ReplaceLinksAsync(Guid sourceItemId, Guid targetItemId, IProgress<int>? remaining, CancellationToken token)
        {
            if (_owner.Client is not { } client)
            {
                throw new InvalidOperationException("Sign in to Second Life first.");
            }

            var links = InventoryLinkReplacer.FindLinks(_owner.InventoryCache, sourceItemId);
            var result = await InventoryLinkReplacer.ReplaceAsync(client, _owner.InventoryCache, sourceItemId, targetItemId, remaining, token).ConfigureAwait(true);
            foreach (var folderId in links.Select(link => link.ParentId).Distinct())
            {
                if (FindFolderNode(folderId, InventorySource.Personal) is { IsLoaded: true } folder)
                {
                    await LoadFolderAsync(folder).ConfigureAwait(true);
                }
            }

            return result;
        }

        public event EventHandler<InventoryTreeNodeViewModel>? ReplaceLinksRequested;

        public void RequestReplaceLinks(InventoryTreeNodeViewModel node) => ReplaceLinksRequested?.Invoke(this, node);
    }
}

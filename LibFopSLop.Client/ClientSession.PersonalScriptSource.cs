using System.Text;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record PersonalScriptSource(Guid ItemId, Guid AssetId, string Source, int PacketCount)
    {
        public override string ToString()
        {
            return nameof(PersonalScriptSource);
        }
    }

    public sealed record PersonalScriptSourceReadEvent(PersonalScriptSource Script) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public async Task<PersonalScriptSource> GetPersonalScriptSourceAsync(Guid itemId, CancellationToken token)
        {
            var details = await ReadOwnedPersonalScriptAsync(itemId, token).ConfigureAwait(false);
            var login = _login!;
            const int LslTextAssetType = 10;
            var parameters = new SimInventoryAssetParameters(login.Agent, login.Session, login.Agent, Guid.Empty, itemId, details.AssetId ?? Guid.Empty, LslTextAssetType);
            var asset = await DownloadInventoryAssetAsync(parameters, GridHttp.MaximumScriptSourceBytes, "AbortPersonalScriptDownload", token).ConfigureAwait(false);
            string source;
            try
            {
                source = new UTF8Encoding(false, true).GetString(asset.Data.Span);
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidOperationException("PersonalScriptSourceInvalidUtf8");
            }
            var result = new PersonalScriptSource(itemId, asset.AssetId, source, asset.PacketCount);
            _events.TryWrite(new PersonalScriptSourceReadEvent(result));
            return result;
        }

        private async Task<InventoryItemDetails> ReadOwnedPersonalScriptAsync(Guid itemId, CancellationToken token)
        {
            var details = await FetchInventoryItemDetailsAsync(itemId, InventorySource.Personal, token).ConfigureAwait(false);
            const int LslTextAssetType = 10;
            const int ScriptInventoryType = 10;
            const uint RequiredPermissions = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify);
            if (details.Item.AssetType != LslTextAssetType || details.Item.InventoryType != ScriptInventoryType || details.OwnerId != AgentId
                || details.IsGroupOwned == true || details.OwnerMask is not { } mask || (mask & RequiredPermissions) != RequiredPermissions)
            {
                throw new InvalidOperationException("OwnedCopyableModifiablePersonalScriptRequired");
            }
            return details;
        }
    }
}

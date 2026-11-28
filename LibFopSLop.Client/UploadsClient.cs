using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>Uploads personal inventory assets through the viewer's NewFileAgentInventory capability.</summary>
    public sealed class UploadsClient
    {
        private readonly SecondLifeClient _client;

        internal UploadsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Account benefits reported by the login reply, including upload prices and limits. Null when the grid omits them.</summary>
        public ViewerBenefits? Benefits => _client.GetConnectedSession().LoginBenefits;

        /// <summary>Uploads caller-encoded JPEG2000 bytes as a personal texture and confirms the created item by readback.</summary>
        /// <summary>Reads the region's mesh upload permission (MeshUploadFlag capability).</summary>
        public Task<Protocol.Http.MeshUploadPermission> GetMeshUploadPermissionAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMeshUploadPermissionAsync(cancellationToken);
        }
        public Task<UploadedAsset> UploadTextureAsync(ReadOnlyMemory<byte> jpeg2000, string name, string description = "",
            Guid? folderId = null, CancellationToken cancellationToken = default)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Texture, jpeg2000)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
            }, cancellationToken);
        }

        /// <summary>Uploads a sound asset, which the grid bills per the account's benefits and requires caller-encoded bytes.</summary>
        public Task<UploadedAsset> UploadSoundAsync(ReadOnlyMemory<byte> sound, string name, string description = "",
            Guid? folderId = null, CancellationToken cancellationToken = default)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Sound, sound)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
            }, cancellationToken);
        }

        /// <summary>Uploads an animation asset, which the grid bills per the account's benefits and requires the viewer's animation format.</summary>
        public Task<UploadedAsset> UploadAnimationAsync(ReadOnlyMemory<byte> animation, string name, string description = "",
            Guid? folderId = null, CancellationToken cancellationToken = default)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Animation, animation)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
            }, cancellationToken);
        }

        /// <summary>Uploads one asset with explicit permissions and expected cost; the balance is checked before any request is sent.</summary>
        public Task<UploadedAsset> UploadAsync(AssetUploadRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return _client.GetConnectedSession().UploadAssetAsync(request, cancellationToken);
        }
    }
}

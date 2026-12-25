using LibFopSLop.Client.Models;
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
        public Task<UploadedAsset> UploadTextureAsync(ReadOnlyMemory<byte> jpeg2000, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default, AssetUploadPermissions? permissions = null)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Texture, jpeg2000)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
                Permissions = permissions ?? AssetUploadPermissions.Default,
            }, cancellationToken);
        }

        /// <summary>Uploads a sound asset, which the grid bills per the account's benefits and requires caller-encoded bytes.</summary>
        public Task<UploadedAsset> UploadSoundAsync(ReadOnlyMemory<byte> sound, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default, AssetUploadPermissions? permissions = null)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Sound, sound)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
                Permissions = permissions ?? AssetUploadPermissions.Default,
            }, cancellationToken);
        }

        /// <summary>Uploads an animation asset, which the grid bills per the account's benefits and requires the viewer's animation format.</summary>
        public Task<UploadedAsset> UploadAnimationAsync(ReadOnlyMemory<byte> animation, string name, string description = "", Guid? folderId = null, CancellationToken cancellationToken = default, AssetUploadPermissions? permissions = null)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Animation, animation)
            {
                Name = name,
                Description = description,
                FolderId = folderId,
                Permissions = permissions ?? AssetUploadPermissions.Default,
            }, cancellationToken);
        }

        /// <summary>
        /// Uploads a caller-encoded JPEG2000 snapshot as a texture asset with inventory_type "snapshot" into the
        /// snapshot folder, using the viewer's full-permission next-owner mask (llsnapshotlivepreview.cpp:1060-1074).
        /// Empty or non-printable names/descriptions are substituted/stripped exactly as the upload layer does.
        /// </summary>
        public Task<UploadedAsset> UploadSnapshotAsync(ReadOnlyMemory<byte> jpeg2000, string? name = null,
            string? description = null, Guid? folderId = null, CancellationToken cancellationToken = default)
        {
            return UploadAsync(new AssetUploadRequest(AssetUploadKind.Snapshot, jpeg2000)
            {
                Name = name ?? string.Empty,
                Description = description ?? string.Empty,
                FolderId = folderId,
                Permissions = new AssetUploadPermissions(0, 0, 0x7FFFFFFF),
            }, cancellationToken);
        }

        /// <summary>
        /// Sends a model to be weighed and priced. Nothing is charged or kept; the answer carries the address the upload
        /// itself goes to, which the simulator holds for a while.
        /// </summary>
        public Task<ModelUploadQuote> GetModelQuoteAsync(ModelUpload upload, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(upload);
            return _client.GetConnectedSession().GetModelQuoteAsync(upload, cancellationToken);
        }

        /// <summary>Uploads a quoted model as one object into the inventory and charges the quoted price. Never sent twice.</summary>
        public Task<UploadedModel> UploadModelAsync(ModelUploadQuote quote, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(quote);
            return _client.GetConnectedSession().UploadModelAsync(quote, cancellationToken);
        }

        /// <summary>Uploads one asset with explicit permissions and expected cost; the balance is checked before any request is sent.</summary>
        public Task<UploadedAsset> UploadAsync(AssetUploadRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return _client.GetConnectedSession().UploadAssetAsync(request, cancellationToken);
        }

        /// <summary>
        /// Sends a snapshot postcard through SendPostcard (llpostcard.cpp:35-65; llviewerassetupload.cpp:854-980):
        /// the postcard fields and global position go to the capability, the JPEG bytes to the returned uploader, and
        /// "state" = "complete" reports success. Returns false on a missing capability or upload failure.
        /// </summary>
        public Task<bool> SendPostcardAsync(string toEmail, string fromName, string subject, string message,
            ReadOnlyMemory<byte> jpegBytes, double globalX, double globalY, double globalZ,
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendPostcardAsync(toEmail, fromName, subject, message, jpegBytes, globalX, globalY, globalZ, cancellationToken);
        }
    }
}

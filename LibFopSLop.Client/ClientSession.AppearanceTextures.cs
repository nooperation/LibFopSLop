namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>
        /// Downloads one server-baked avatar texture from the agent-appearance service named by the login response.
        /// The viewer builds &lt;base&gt;/texture/&lt;avatar&gt;/&lt;part&gt;/&lt;texture&gt; and sends image/x-j2c
        /// (llvoavatar.cpp:6089-6107). Baked assets are not served by ViewerAsset.
        /// </summary>
        public async Task<byte[]> GetAvatarBakedTextureAsync(
            Guid avatarId,
            string textureName,
            Guid textureId,
            CancellationToken token)
        {
            CheckBakedTexture(avatarId, textureName, textureId);
            return await GetCachedAssetAsync(Protocol.Http.ViewerAssetType.Texture, textureId, request => DownloadAvatarBakedTextureAsync(avatarId, textureName, textureId, request), token).ConfigureAwait(false);
        }

        /// <summary>
        /// The first <paramref name="maximumBytes"/> of a baked texture, which hold all of it in fewer details. Taken from the
        /// asset cache when the whole of it is there; a partial one is not stored.
        /// </summary>
        public async Task<byte[]> GetAvatarBakedTextureStartAsync(
            Guid avatarId,
            string textureName,
            Guid textureId,
            int maximumBytes,
            CancellationToken token)
        {
            CheckBakedTexture(avatarId, textureName, textureId);
            ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 1);
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _stopToken);
            var bytes = await TryGetCachedViewerAssetAsync(Protocol.Http.ViewerAssetType.Texture, textureId, request.Token).ConfigureAwait(false);
            if (bytes is null)
            {
                var start = await _services.CapabilitiesHttp!
                    .GetAbsoluteAssetStartAsync(GetBakedTextureUri(avatarId, textureName, textureId), maximumBytes, request.Token)
                    .ConfigureAwait(false);
                bytes = start.Bytes;
                if (start.Complete)
                {
                    await StoreViewerAssetAsync(Protocol.Http.ViewerAssetType.Texture, textureId, bytes, request.Token).ConfigureAwait(false);
                }
            }

            return bytes.Length > maximumBytes ? bytes.AsSpan(0, maximumBytes).ToArray() : bytes;
        }

        private static void CheckBakedTexture(Guid avatarId, string textureName, Guid textureId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(textureName);
            if (textureName.Any(character => char.IsAsciiLetterOrDigit(character) == false && character != '_') == true)
            {
                throw new ArgumentException("The avatar texture part name contains unsupported characters.", nameof(textureName));
            }
        }

        private Task<byte[]> DownloadAvatarBakedTextureAsync(Guid avatarId, string textureName, Guid textureId, CancellationToken token) =>
            _services.CapabilitiesHttp!.GetAbsoluteAssetAsync(GetBakedTextureUri(avatarId, textureName, textureId), token);

        private Uri GetBakedTextureUri(Guid avatarId, string textureName, Guid textureId)
        {
            var login = _login ?? throw new InvalidOperationException("The session is not connected.");
            var appearanceService = login.AppearanceService
                ?? throw new InvalidOperationException("The login response did not provide an agent appearance service.");
            var baseUri = appearanceService.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) == true
                ? appearanceService
                : new Uri(appearanceService.AbsoluteUri + "/", UriKind.Absolute);
            return new Uri(
                baseUri,
                "texture/" + avatarId.ToString("D") + "/" + textureName + "/" + textureId.ToString("D"));
        }
    }
}

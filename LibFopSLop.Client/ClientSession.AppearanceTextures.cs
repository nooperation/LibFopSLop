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
            ArgumentOutOfRangeException.ThrowIfEqual(avatarId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfEqual(textureId, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(textureName);
            if (textureName.Any(character => char.IsAsciiLetterOrDigit(character) == false && character != '_') == true)
            {
                throw new ArgumentException("The avatar texture part name contains unsupported characters.", nameof(textureName));
            }

            return await GetCachedAssetAsync(Protocol.Http.ViewerAssetType.Texture, textureId, request => DownloadAvatarBakedTextureAsync(avatarId, textureName, textureId, request), token).ConfigureAwait(false);
        }

        private async Task<byte[]> DownloadAvatarBakedTextureAsync(Guid avatarId, string textureName, Guid textureId, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("The session is not connected.");
            var appearanceService = login.AppearanceService
                ?? throw new InvalidOperationException("The login response did not provide an agent appearance service.");
            var baseUri = appearanceService.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) == true
                ? appearanceService
                : new Uri(appearanceService.AbsoluteUri + "/", UriKind.Absolute);
            var uri = new Uri(
                baseUri,
                "texture/" + avatarId.ToString("D") + "/" + textureName + "/" + textureId.ToString("D"));
            return await _services.CapabilitiesHttp!.GetAbsoluteAssetAsync(uri, token).ConfigureAwait(false);
        }
    }
}

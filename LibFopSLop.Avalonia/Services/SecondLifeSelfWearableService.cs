using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Builds the self avatar's body-region textures from the Current Outfit Folder instead of waiting for
    /// the appearance service bake. Peers keep using the server bake because their wearable assets are not
    /// transmitted to the client.
    /// </summary>
    public sealed class SecondLifeSelfWearableService
    {
        private const int MaximumWearableCacheEntries = 128;

        private readonly WorldTextureAssetService _textures;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<Guid, CachedWearable> _wearables = [];

        public SecondLifeSelfWearableService(WorldTextureAssetService textures)
        {
            _textures = textures;
        }

        public async Task<IReadOnlyList<SecondLifeComposedTexture>?> ComposeAsync(
            SecondLifeClient client,
            Guid avatarId,
            ReadOnlyMemory<byte> visualParameters,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (avatarId == Guid.Empty)
            {
                return null;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var definition = SecondLifeAvatarGeometryBuilder.Definition;
                var weights = SecondLifeAvatarGeometryBuilder.DecodeVisualParameterWeights(definition, visualParameters.Span);
                var sex = SecondLifeAvatarGeometryBuilder.ResolveSex(definition, weights);
                var outfit = await client.Appearance.FetchCurrentOutfitAsync(cancellationToken).ConfigureAwait(false);
                var wearables = new List<SecondLifeWearableInstance>();
                foreach (var link in outfit.Links)
                {
                    if (link.IsFolderLink == true || link.Item is not { } item || item.AssetType is not (5 or 13))
                    {
                        continue;
                    }

                    var type = item.Flags is { } flags ? flags & 0xff : -1;
                    if (type is < 0 or > 16)
                    {
                        continue;
                    }

                    try
                    {
                        if (_wearables.TryGetValue(link.TargetId, out var cached) == false)
                        {
                            var assetType = item.AssetType == 13
                                ? ViewerAssetType.BodyPart
                                : ViewerAssetType.Clothing;
                            var asset = await client.Inventory.GetInventoryAssetAsync(
                                link.TargetId,
                                InventorySource.Personal,
                                assetType,
                                cancellationToken).ConfigureAwait(false);
                            var wearable = SecondLifeWearable.Parse(asset);
                            var textures = new Dictionary<int, WorldTextureAsset>();
                            foreach (var pair in wearable.Textures)
                            {
                                var texture = await _textures.GetAsync(client, pair.Value, cancellationToken).ConfigureAwait(false);
                                if (texture is not null)
                                {
                                    textures[pair.Key] = texture;
                                }
                            }

                            cached = new CachedWearable(wearable, textures);
                            if (textures.Count > 0)
                            {
                                if (_wearables.Count >= MaximumWearableCacheEntries)
                                {
                                    _wearables.Clear();
                                }

                                _wearables[link.TargetId] = cached;
                            }
                        }

                        if (cached.Textures.Count == 0)
                        {
                            continue;
                        }

                        var wearableWeights = new Dictionary<int, float>(cached.Wearable.Parameters);
                        SecondLifeAvatarGeometryBuilder.ApplyDrivers(definition, wearableWeights);
                        wearables.Add(new SecondLifeWearableInstance(
                            cached.Wearable.Type,
                            cached.Textures,
                            wearableWeights));
                    }
                    catch (Exception exception) when (exception is GridException or InvalidDataException or IOException or InvalidOperationException)
                    {
                        Debug.WriteLine($"Self wearable {link.TargetId} could not be composed: {exception}");
                    }
                }

                if (wearables.Count == 0)
                {
                    return null;
                }

                return SecondLifeWearableCompositor.Compose(definition, wearables, weights, sex);
            }
            catch (Exception exception) when (exception is GridException or InvalidDataException or IOException or InvalidOperationException)
            {
                Debug.WriteLine($"Self wearable composition failed: {exception}");
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        private sealed record CachedWearable(
            SecondLifeWearable Wearable,
            IReadOnlyDictionary<int, WorldTextureAsset> Textures);
    }
}

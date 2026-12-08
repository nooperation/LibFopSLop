using System.Diagnostics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// One self-avatar composition: the client-composed body textures and the raw visual parameters of every
    /// worn wearable. The appearance message is only the region's record of the outfit; for the self avatar the
    /// worn wearables are authoritative (LLWearable::writeToAvatar).
    /// </summary>
    public sealed record SecondLifeSelfWearableComposition(
        IReadOnlyList<SecondLifeComposedTexture> Textures,
        IReadOnlyDictionary<int, float> Weights);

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

        public async Task<SecondLifeSelfWearableComposition?> ComposeAsync(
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
                var wornWeights = new Dictionary<int, float>();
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
                                var texture = await _textures.GetAsync(client, pair.Value, cancellationToken, prioritize: true).ConfigureAwait(false);
                                if (texture is not null)
                                {
                                    textures[pair.Key] = texture;
                                }
                            }

                            cached = new CachedWearable(wearable, textures);
                            if (_wearables.Count >= MaximumWearableCacheEntries)
                            {
                                _wearables.Clear();
                            }

                            _wearables[link.TargetId] = cached;
                        }

                        // Hair and skirt items can be worn without any renderable texture; their saved
                        // parameters still shape the body through the avatar_lad morph targets.
                        foreach (var pair in cached.Wearable.Parameters)
                        {
                            wornWeights[pair.Key] = pair.Value;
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
                        DiagnosticsHub.Record("avatar-wearable", "Worn wearable could not be loaded.", new
                        {
                            itemId = link.TargetId,
                            type,
                            error = exception.GetType().Name,
                            code = (exception as GridException)?.Code.ToString(),
                            status = (exception as GridException)?.HttpStatus,
                            message = exception.Message,
                        });
                        Debug.WriteLine($"Self wearable {link.TargetId} could not be composed: {exception}");
                    }
                }

                if (wearables.Count == 0)
                {
                    return null;
                }

                DiagnosticsHub.Record("avatar-wearable", "Loaded self wearable layers.", new
                {
                    layers = wearables.Select(wearable => new
                    {
                        wearable.Type,
                        textures = wearable.Textures.Select(pair => new { slot = pair.Key, id = pair.Value.Id }).ToArray(),
                    }).ToArray(),
                });

                return new SecondLifeSelfWearableComposition(
                    SecondLifeWearableCompositor.Compose(definition, wearables, weights, sex),
                    wornWeights);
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

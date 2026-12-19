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

    /// <summary>One worn wearable as the appearance editor sees it: the COF link, the target item and the parsed asset.</summary>
    public sealed record SecondLifeWornWearable(
        Guid LinkId,
        InventoryItem Item,
        int Type,
        SecondLifeWearable Wearable)
    {
        public Guid ItemId => Item.Id;

        public bool CanModify => Item.OwnerMask is not { } mask || (mask & 0x4000) != 0;

        public bool CanCopy => Item.OwnerMask is not { } mask || (mask & 0x8000) != 0;
    }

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
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, WorldTextureAsset> _editTextures = new();
        private const int MaximumEditTextures = 64;
        private readonly Lock _stateLock = new();
        private Snapshot? _snapshot;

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
                var worn = new List<(SecondLifeWornWearable Worn, CachedWearable Cached)>();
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
                        // Keyed by asset so a saved edit (same item, new asset) is fetched again.
                        var cacheKey = item.AssetId is { } assetId && assetId != Guid.Empty ? assetId : link.TargetId;
                        if (_wearables.TryGetValue(cacheKey, out var cached) == false)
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

                            _wearables[cacheKey] = cached;
                        }

                        // Hair and skirt items can be worn without any renderable texture; their saved
                        // parameters still shape the body through the avatar_lad morph targets.
                        foreach (var pair in cached.Wearable.Parameters)
                        {
                            wornWeights[pair.Key] = pair.Value;
                        }

                        worn.Add((new SecondLifeWornWearable(link.Id, item, cached.Wearable.Type, cached.Wearable), cached));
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

                lock (_stateLock)
                {
                    _snapshot = new Snapshot(worn, weights, sex);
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

        /// <summary>
        /// Loads every texture the edited wearables name that the outfit's cached layers do not have yet (a picked texture,
        /// a local file), so <see cref="Recompose"/> stays network-free. IMG_INVISIBLE and IMG_DEFAULT_AVATAR need no pixels;
        /// the compositor only reads their ids. Returns how many were fetched.
        /// </summary>
        public async Task<int> EnsureEditTexturesAsync(
            SecondLifeClient client,
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(edits);
            Snapshot? snapshot;
            lock (_stateLock)
            {
                snapshot = _snapshot;
            }

            if (snapshot is null)
            {
                return 0;
            }

            var loaded = 0;
            foreach (var (worn, cached) in snapshot.Worn)
            {
                if (edits.TryGetValue(worn.ItemId, out var edited) == false)
                {
                    continue;
                }

                foreach (var pair in edited.Textures)
                {
                    var id = pair.Value;
                    if ((cached.Textures.TryGetValue(pair.Key, out var have) && have.Id == id) || _editTextures.ContainsKey(id))
                    {
                        continue;
                    }

                    var texture = SecondLifeAvatarTextureIds.IsRenderable(id)
                        ? await _textures.GetAsync(client, id, cancellationToken, prioritize: true).ConfigureAwait(false)
                        : new WorldTextureAsset(id, 1, 1, new byte[4], HasAlpha: false);
                    if (texture is null)
                    {
                        continue;
                    }

                    if (_editTextures.Count >= MaximumEditTextures)
                    {
                        _editTextures.Clear();
                    }

                    _editTextures[id] = texture;
                    loaded++;
                }
            }

            return loaded;
        }

        /// <summary>Drops textures loaded for unsaved edits (the editor closed); saved ones are cached with the outfit.</summary>
        public void ClearEditTextures()
        {
            _editTextures.Clear();
            _composeCache.Clear();
        }

        /// <summary>
        /// Appearance-editing compose state: snapshots below the edited layers and the collapsed layers above them, so a
        /// slider step re-renders only the edited layers. Dropped with the edit textures when the editor closes.
        /// </summary>
        public SecondLifeComposeCache ComposeCache => _composeCache;

        private readonly SecondLifeComposeCache _composeCache = new();

        /// <summary>The wearables of the last composition, in outfit order; empty before the first one.</summary>
        public IReadOnlyList<SecondLifeWornWearable> WornWearables
        {
            get
            {
                lock (_stateLock)
                {
                    return _snapshot is { } snapshot ? snapshot.Worn.Select(entry => entry.Worn).ToArray() : [];
                }
            }
        }

        /// <summary>
        /// Recomposes the last outfit without any network work, replacing the listed items' wearables with edited copies, as
        /// the official viewer previews unsaved edits on the self avatar (LLVOAvatarSelf mUseLocalAppearance while editing).
        /// The edited weights also override the appearance message's, since the worn wearables are authoritative for self.
        /// Returns null before the first composition. Pure CPU work: call it off the UI thread.
        /// </summary>
        public SecondLifeSelfWearableComposition? Recompose(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            bool composeTextures = true,
            IReadOnlySet<string>? regions = null)
        {
            return Recompose(edits, composeTextures, regions, SecondLifeWearableCompositor.DefaultMaximumDimension, _composeCache);
        }

        /// <summary>
        /// The layer sets one param reads, composed with that param set on one worn wearable (an appearance slider hint's
        /// texture, LLVisualParamHint::preRender's updateComposites). Small and uncached so the live preview's cache keeps
        /// the edited state; null without an outfit, or when the param reads no layer set.
        /// </summary>
        public IReadOnlyList<SecondLifeComposedTexture>? ComposeHint(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            Guid itemId,
            int parameterId,
            float weight,
            int maximumDimension)
        {
            ArgumentNullException.ThrowIfNull(edits);
            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            var regions = SecondLifeWearableCompositor.RegionsAffectedBy(definition, [parameterId]);
            if (regions.Count == 0)
            {
                return null;
            }

            SecondLifeWearable? wearable = edits.TryGetValue(itemId, out var edited) ? edited : null;
            if (wearable is null)
            {
                lock (_stateLock)
                {
                    wearable = _snapshot?.Worn.FirstOrDefault(entry => entry.Worn.ItemId == itemId).Cached?.Wearable;
                }
            }

            if (wearable is null)
            {
                return null;
            }

            var parameters = new Dictionary<int, float>(wearable.Parameters) { [parameterId] = weight };
            var hinted = new Dictionary<Guid, SecondLifeWearable>(edits) { [itemId] = wearable with { Parameters = parameters } };
            return Recompose(hinted, composeTextures: true, regions, maximumDimension, cache: null)?.Textures;
        }

        /// <summary>Tests: an outfit of untextured wearables, as a completed load would leave it.</summary>
        internal void SeedForTests(IReadOnlyList<SecondLifeWornWearable> worn, IReadOnlyDictionary<int, float> weights, SecondLifeVisualParamSex sex)
        {
            var entries = worn.Select(entry => (entry, new CachedWearable(entry.Wearable, new Dictionary<int, WorldTextureAsset>()))).ToArray();
            lock (_stateLock)
            {
                _snapshot = new Snapshot(entries, weights, sex);
            }
        }

        private SecondLifeSelfWearableComposition? Recompose(
            IReadOnlyDictionary<Guid, SecondLifeWearable> edits,
            bool composeTextures,
            IReadOnlySet<string>? regions,
            int maximumDimension,
            SecondLifeComposeCache? cache)
        {
            ArgumentNullException.ThrowIfNull(edits);
            Snapshot? snapshot;
            lock (_stateLock)
            {
                snapshot = _snapshot;
            }

            if (snapshot is null || snapshot.Worn.Count == 0)
            {
                return null;
            }

            var definition = SecondLifeAvatarGeometryBuilder.Definition;
            var wornWeights = new Dictionary<int, float>();
            var instances = new List<SecondLifeWearableInstance>(snapshot.Worn.Count);
            foreach (var (worn, cached) in snapshot.Worn)
            {
                var wearable = edits.TryGetValue(worn.ItemId, out var edited) ? edited : cached.Wearable;
                foreach (var pair in wearable.Parameters)
                {
                    wornWeights[pair.Key] = pair.Value;
                }

                if (composeTextures)
                {
                    var weights = new Dictionary<int, float>(wearable.Parameters);
                    SecondLifeAvatarGeometryBuilder.ApplyDrivers(definition, weights);
                    instances.Add(new SecondLifeWearableInstance(
                        wearable.Type,
                        ReferenceEquals(wearable, cached.Wearable) ? cached.Textures : EditedTextures(wearable, cached),
                        weights));
                }
            }

            if (composeTextures == false)
            {
                return new SecondLifeSelfWearableComposition([], wornWeights);
            }

            var global = new Dictionary<int, float>(snapshot.Weights);
            foreach (var pair in wornWeights)
            {
                global[pair.Key] = pair.Value;
            }

            SecondLifeAvatarGeometryBuilder.ApplyDrivers(definition, global);
            return new SecondLifeSelfWearableComposition(
                // A pending shape edit of "male" (80) previews the other sex's layer params (updateSexDependentLayerSets).
                SecondLifeWearableCompositor.Compose(
                    definition,
                    instances,
                    global,
                    global.TryGetValue(80, out var male) ? (male > 0.5f ? SecondLifeVisualParamSex.Male : SecondLifeVisualParamSex.Female) : snapshot.Sex,
                    maximumDimension,
                    regions: regions,
                    parallel: true,
                    cache: cache),
                wornWeights);
        }

        /// <summary>
        /// The layer textures of an edited wearable: unchanged slots reuse the outfit's decoded textures, changed ones come
        /// from <see cref="EnsureEditTexturesAsync"/>. A slot whose texture has not loaded yet is left out, so that layer
        /// draws nothing until it arrives.
        /// </summary>
        private IReadOnlyDictionary<int, WorldTextureAsset> EditedTextures(SecondLifeWearable wearable, CachedWearable cached)
        {
            Dictionary<int, WorldTextureAsset>? result = null;
            foreach (var pair in wearable.Textures)
            {
                if (cached.Textures.TryGetValue(pair.Key, out var have) && have.Id == pair.Value)
                {
                    continue;
                }

                result ??= new Dictionary<int, WorldTextureAsset>(cached.Textures);
                if (_editTextures.TryGetValue(pair.Value, out var texture))
                {
                    result[pair.Key] = texture;
                }
                else
                {
                    result.Remove(pair.Key);
                }
            }

            return result ?? cached.Textures;
        }

        private sealed record Snapshot(
            IReadOnlyList<(SecondLifeWornWearable Worn, CachedWearable Cached)> Worn,
            IReadOnlyDictionary<int, float> Weights,
            SecondLifeVisualParamSex Sex);

        private sealed record CachedWearable(
            SecondLifeWearable Wearable,
            IReadOnlyDictionary<int, WorldTextureAsset> Textures);
    }
}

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
        IReadOnlyDictionary<int, float> Weights)
    {
        /// <summary>A worn piece could not be loaded and is missing from this.</summary>
        public bool IsIncomplete { get; init; }
    }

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
    public sealed class SecondLifeSelfWearableService : ITrimmableCache
    {
        internal static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(1);

        private static readonly TimeSpan s_pressureIdleTime = TimeSpan.FromSeconds(10);

        private long _lastUse = Stopwatch.GetTimestamp();
        private long _releases;
        private long _releasedBytes;
        private readonly Func<SecondLifeClient, Guid, CancellationToken, Task<WorldTextureAsset?>> _load;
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
            _load = (client, id, token) => _textures.GetAsync(client, id, token, prioritize: true);
        }

        internal SecondLifeSelfWearableService(Func<SecondLifeClient, Guid, CancellationToken, Task<WorldTextureAsset?>> load)
            : this(new WorldTextureAssetService())
        {
            _load = load;
        }

        /// <summary>True while the appearance editor is open: every slider step needs the textures at once.</summary>
        public bool IsEditing { get; set; }

        string ITrimmableCache.Name => "ownClothing";

        // With the 3D view gone or in the background nobody sees it; it comes back from the disk cache
        int ITrimmableCache.TrimPriority => 6;

        long ITrimmableCache.EstimatedBytes
        {
            get
            {
                lock (_stateLock)
                {
                    return HeldBytesLocked();
                }
            }
        }

        internal (long Releases, long Bytes) Released => (Interlocked.Read(ref _releases), Interlocked.Read(ref _releasedBytes));

        // Not between loading and composing
        long ITrimmableCache.Trim(MemoryPressure level) => level >= MemoryPressure.Elevated && IsUnusedFor(s_pressureIdleTime) ? ReleaseTextures() : 0;

        void ITrimmableCache.TidyIdle() => ReleaseIfIdle(IdleTime);

        internal void ReleaseIfIdle(TimeSpan idle)
        {
            if (IsUnusedFor(idle))
            {
                ReleaseTextures();
            }

            SecondLifeWearableCompositor.ReleaseStaticImagesIfIdle(idle);
        }

        private bool IsUnusedFor(TimeSpan time) => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastUse)) >= time;

        /// <summary>False after <see cref="EnsureWornTexturesAsync"/> failed: composing now would leave the avatar without its layers.</summary>
        public bool HasWornTextures
        {
            get
            {
                lock (_stateLock)
                {
                    return _snapshot is null || _snapshot.Worn.All(static entry => entry.Cached.Textures is not null);
                }
            }
        }

        /// <summary>
        /// The decoded clothing layers, about 2 MB each. Between two changes of the outfit nothing reads them: what was
        /// composed from them is in the scene.
        /// </summary>
        private long ReleaseTextures()
        {
            // Held while an outfit is being put together
            if (IsEditing || _gate.Wait(0) == false)
            {
                return 0;
            }

            try
            {
                long bytes;
                lock (_stateLock)
                {
                    bytes = HeldBytesLocked();
                    foreach (var cached in Known())
                    {
                        cached.Textures = null;
                    }
                }

                bytes = Math.Max(bytes, ((ITrimmableCache)_textures).Trim(MemoryPressure.Critical));
                if (bytes > 0)
                {
                    Interlocked.Increment(ref _releases);
                    Interlocked.Add(ref _releasedBytes, bytes);
                }

                return bytes;
            }
            finally
            {
                _gate.Release();
            }
        }

        private IEnumerable<CachedWearable> Known() =>
            _wearables.Values.Concat(_snapshot is { } snapshot ? snapshot.Worn.Select(static entry => entry.Cached) : []).Distinct();

        private long HeldBytesLocked()
        {
            return Known()
                .SelectMany(static cached => cached.Textures?.Values ?? [])
                .Distinct()
                .Sum(static texture => (texture.Rgba?.LongLength ?? 0) + (texture.MipLevels?.Sum(static level => level.LongLength) ?? 0));
        }

        /// <summary>Loads the worn layers again that were let go of. Before <see cref="Recompose"/> and <see cref="ComposeHint"/>.</summary>
        public async Task EnsureWornTexturesAsync(SecondLifeClient client, CancellationToken cancellationToken)
        {
            Interlocked.Exchange(ref _lastUse, Stopwatch.GetTimestamp());
            Snapshot? snapshot;
            lock (_stateLock)
            {
                snapshot = _snapshot;
            }

            if (snapshot is null || snapshot.Worn.All(static entry => entry.Cached.Textures is not null))
            {
                return;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (var (_, cached) in snapshot.Worn)
                {
                    await LoadTexturesAsync(client, cached, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<IReadOnlyDictionary<int, WorldTextureAsset>> LoadTexturesAsync(
            SecondLifeClient client,
            CachedWearable cached,
            CancellationToken cancellationToken)
        {
            if (cached.Textures is { } held && cached.LacksTextures == false)
            {
                return held;
            }

            var textures = new Dictionary<int, WorldTextureAsset>();
            var lacksTextures = false;
            foreach (var pair in cached.Wearable.Textures)
            {
                var texture = await _load(client, pair.Value, cancellationToken).ConfigureAwait(false);
                if (texture is not null)
                {
                    textures[pair.Key] = texture;
                }
                else
                {
                    lacksTextures |= SecondLifeAvatarTextureIds.IsRenderable(pair.Value);
                }
            }

            cached.LacksTextures = lacksTextures;
            cached.Textures = textures;
            return textures;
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
            Interlocked.Exchange(ref _lastUse, Stopwatch.GetTimestamp());
            try
            {
                var definition = SecondLifeAvatarGeometryBuilder.Definition;
                var weights = SecondLifeAvatarGeometryBuilder.DecodeVisualParameterWeights(definition, visualParameters.Span);
                var sex = SecondLifeAvatarGeometryBuilder.ResolveSex(definition, weights);
                var outfit = await client.Appearance.FetchCurrentOutfitAsync(cancellationToken).ConfigureAwait(false);
                var wearables = new List<SecondLifeWearableInstance>();
                var worn = new List<(SecondLifeWornWearable Worn, CachedWearable Cached)>();
                var wornWeights = new Dictionary<int, float>();
                var isIncomplete = false;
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
                            cached = new CachedWearable(SecondLifeWearable.Parse(asset));
                            await LoadTexturesAsync(client, cached, cancellationToken).ConfigureAwait(false);
                            lock (_stateLock)
                            {
                                if (_wearables.Count >= MaximumWearableCacheEntries)
                                {
                                    _wearables.Clear();
                                }

                                _wearables[cacheKey] = cached;
                            }
                        }

                        var textures = await LoadTexturesAsync(client, cached, cancellationToken).ConfigureAwait(false);
                        isIncomplete |= cached.LacksTextures;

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
                            textures,
                            wearableWeights));
                    }
                    catch (Exception exception) when (exception is GridException or InvalidDataException or IOException or InvalidOperationException or System.Net.Http.HttpRequestException)
                    {
                        isIncomplete = true;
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
                    wornWeights)
                {
                    IsIncomplete = isIncomplete,
                };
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
            await EnsureWornTexturesAsync(client, cancellationToken).ConfigureAwait(false);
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
                    if ((cached.Textures is { } held && held.TryGetValue(pair.Key, out var have) && have.Id == id) || _editTextures.ContainsKey(id))
                    {
                        continue;
                    }

                    var texture = SecondLifeAvatarTextureIds.IsRenderable(id)
                        ? await _load(client, id, cancellationToken).ConfigureAwait(false)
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
            var entries = worn.Select(entry => (entry, new CachedWearable(entry.Wearable) { Textures = new Dictionary<int, WorldTextureAsset>() })).ToArray();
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
            Interlocked.Exchange(ref _lastUse, Stopwatch.GetTimestamp());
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
                        ReferenceEquals(wearable, cached.Wearable) ? cached.Textures ?? s_noTextures : EditedTextures(wearable, cached),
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
            var held = cached.Textures ?? s_noTextures;
            foreach (var pair in wearable.Textures)
            {
                if (held.TryGetValue(pair.Key, out var have) && have.Id == pair.Value)
                {
                    continue;
                }

                result ??= new Dictionary<int, WorldTextureAsset>(held);
                if (_editTextures.TryGetValue(pair.Value, out var texture))
                {
                    result[pair.Key] = texture;
                }
                else
                {
                    result.Remove(pair.Key);
                }
            }

            return result ?? held;
        }

        private sealed record Snapshot(
            IReadOnlyList<(SecondLifeWornWearable Worn, CachedWearable Cached)> Worn,
            IReadOnlyDictionary<int, float> Weights,
            SecondLifeVisualParamSex Sex);

        private static readonly IReadOnlyDictionary<int, WorldTextureAsset> s_noTextures = new Dictionary<int, WorldTextureAsset>();

        private sealed class CachedWearable(SecondLifeWearable wearable)
        {
            public SecondLifeWearable Wearable { get; } = wearable;

            /// <summary>By slot; null when not loaded or let go of. Written under <see cref="_gate"/>.</summary>
            public IReadOnlyDictionary<int, WorldTextureAsset>? Textures { get; set; }

            /// <summary>One of its textures could not be loaded; the next composition asks for it again.</summary>
            public bool LacksTextures { get; set; }
        }
    }
}

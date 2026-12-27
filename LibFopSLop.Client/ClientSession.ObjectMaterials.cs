using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One face's PBR override fields from the glTF material override stream.</summary>
    public sealed record ObjectMaterialFaceOverride(int Face, IReadOnlyList<Guid> Textures, IReadOnlyList<double> BaseColor,
        IReadOnlyList<double> EmissiveColor, double? MetallicFactor, double? RoughnessFactor)
    {
        public int? AlphaMode { get; init; }
        public double? AlphaCutoff { get; init; }
        public bool? DoubleSided { get; init; }

        /// <summary>
        /// One entry per glTF texture-info slot (base color, normal, metallic-roughness, emissive); read the same way
        /// the viewer applies the "ti" array, where only the components present are overridden.
        /// </summary>
        public IReadOnlyList<ObjectTextureTransformOverride> TextureTransforms { get; init; } = Array.Empty<ObjectTextureTransformOverride>();
    }

    /// <summary>Delta form of one glTF texture transform; empty components keep the material default.</summary>
    public sealed record ObjectTextureTransformOverride(IReadOnlyList<double> Offset, IReadOnlyList<double> Scale, double? Rotation);

    public sealed record ObjectMaterialOverrideEvent(ulong RegionHandle, uint LocalId, Guid? ObjectId, IReadOnlyList<ObjectMaterialFaceOverride> Faces) : ClientEvent;

    public sealed class ObjectMaterialException : Exception
    {
        public ObjectMaterialException(string code, string? detail = null) : base(code)
        {
            Code = code;
            Detail = detail;
        }

        public string Code { get; }
        public string? Detail { get; }
    }

    /// <summary>
    /// How this session's glTF overrides arrived: messages from the simulator, overrides put on objects that came from
    /// the object cache, and of those the ones the simulator then sent as well, the same or changed.
    /// </summary>
    public readonly record struct MaterialOverrideStatistics(long Messages, long Restored, long SentAgain, long SentChanged);

    /// <summary>One glTF override update in a batched ModifyMaterialParams request.</summary>
    public sealed record ObjectMaterialFaceUpdate(Guid ObjectId, int Face, string GltfJson);

    /// <summary>
    /// One material-asset application in a batched ModifyMaterialParams request. An empty asset id takes the material off the
    /// face (LLGLTFMaterialList::queueApply with a null id, llgltfmateriallist.cpp:340-352).
    /// </summary>
    public sealed record ObjectMaterialAssetUpdate(Guid ObjectId, int Face, Guid AssetId, string? GltfJson = null);

    internal sealed partial class ClientSession
    {
        public async Task SetMaterialOverrideAsync(Guid objectId, int face, string gltfJson, CancellationToken token)
        {
            await SetMaterialOverridesAsync([new ObjectMaterialFaceUpdate(objectId, face, gltfJson)], token).ConfigureAwait(false);
        }

        public Task ClearMaterialOverrideAsync(Guid objectId, int face, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            return SetMaterialOverridesAsync([new ObjectMaterialFaceUpdate(objectId, face, string.Empty)], token);
        }

        /// <summary>Applies glTF overrides to up to 255 faces in one ModifyMaterialParams request.</summary>
        public async Task SetMaterialOverridesAsync(IReadOnlyList<ObjectMaterialFaceUpdate> updates, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(updates);
            if (updates.Count is 0 or > 255)
            {
                throw new ArgumentOutOfRangeException(nameof(updates), "Supply 1-255 material updates.");
            }

            var rows = new List<LlsdXml.Map>(updates.Count);
            foreach (var update in updates)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(update.ObjectId, Guid.Empty);
                ArgumentOutOfRangeException.ThrowIfNegative(update.Face);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(update.Face, 255);
                ValidateGltfJson(update.GltfJson);
                rows.Add(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["object_id"] = new LlsdXml.Scalar<Guid>(update.ObjectId),
                    ["side"] = new LlsdXml.Scalar<int>(update.Face),
                    ["gltf_json"] = new LlsdXml.Scalar<string>(update.GltfJson),
                }));
            }

            await ModifyMaterialParamsAsync(rows, token).ConfigureAwait(false);
        }

        /// <summary>Applies a stored material asset to one face, optionally with an override document.</summary>
        public Task ApplyMaterialAssetAsync(Guid objectId, int face, Guid assetId, string? gltfJson, CancellationToken token)
        {
            return ApplyMaterialAssetsAsync([new ObjectMaterialAssetUpdate(objectId, face, assetId, gltfJson)], token);
        }

        /// <summary>Applies material assets to up to 255 faces in one ModifyMaterialParams request.</summary>
        public async Task ApplyMaterialAssetsAsync(IReadOnlyList<ObjectMaterialAssetUpdate> updates, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(updates);
            if (updates.Count is 0 or > 255)
            {
                throw new ArgumentOutOfRangeException(nameof(updates), "Supply 1-255 material updates.");
            }

            var rows = new List<LlsdXml.Map>(updates.Count);
            foreach (var update in updates)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(update.ObjectId, Guid.Empty);
                ArgumentOutOfRangeException.ThrowIfNegative(update.Face);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(update.Face, 255);
                ValidateGltfJson(update.GltfJson ?? string.Empty);
                rows.Add(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["object_id"] = new LlsdXml.Scalar<Guid>(update.ObjectId),
                    ["side"] = new LlsdXml.Scalar<int>(update.Face),
                    ["asset_id"] = new LlsdXml.Scalar<Guid>(update.AssetId),
                    ["gltf_json"] = new LlsdXml.Scalar<string>(update.GltfJson ?? string.Empty),
                }));
            }

            await ModifyMaterialParamsAsync(rows, token).ConfigureAwait(false);
        }

        private static void ValidateGltfJson(string gltfJson)
        {
            ArgumentNullException.ThrowIfNull(gltfJson);
            if (gltfJson.Length == 0)
            {
                return;
            }

            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(gltfJson);
            }
            catch (System.Text.Json.JsonException)
            {
                throw new ObjectMaterialException("GltfJsonInvalid");
            }
        }

        private async Task ModifyMaterialParamsAsync(IReadOnlyList<LlsdXml.Map> updates, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var body = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Array(updates.Cast<LlsdXml.Value>().ToArray())));
            try
            {
                await WithCapabilityRefreshAsync(context, async (grants, ct) =>
                {
                    var response = await http.PostCapabilityWithRedirectsAsync(grants, "ModifyMaterialParams", body, LlsdXml.MediaType, 5, ct).ConfigureAwait(false);
                    if (response.Status is < 200 or > 299)
                    {
                        throw new GridException(GridErrorCode.ObjectMediaRejected, response.Status);
                    }

                    if (response.Body.Length > 0)
                    {
                        LlsdXml.Value document;
                        try
                        {
                            document = response.ReadLlsdXml();
                        }
                        catch (System.Xml.XmlException)
                        {
                            throw new GridException(GridErrorCode.InvalidCapabilityResponse, response.Status);
                        }

                        // A 200 answer with success=false is a failure; the viewer logs error.message and reports it.
                        if (document is LlsdXml.Map map
                            && map.Entries.GetValueOrDefault("success") is LlsdXml.Scalar<bool> { Data: false })
                        {
                            var message = map.Entries.GetValueOrDefault("message") is LlsdXml.Scalar<string> text ? text.Data : null;
                            throw new ObjectMaterialException("ModifyMaterialParamsRejected", message);
                        }
                    }

                    return true;
                }, linked.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.Code == GridErrorCode.CapabilityNotGranted)
            {
                throw new ObjectMaterialException("ModifyMaterialParamsNotGranted");
            }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong Region, uint LocalId), MaterialOverrideState>
            _materialOverrides = new();
        private long _overrideMessages;
        private long _overridesRestored;
        private long _overridesSentAgain;
        private long _overridesSentChanged;

        public MaterialOverrideStatistics MaterialOverrideStatistics => new(
            Interlocked.Read(ref _overrideMessages),
            Interlocked.Read(ref _overridesRestored),
            Interlocked.Read(ref _overridesSentAgain),
            Interlocked.Read(ref _overridesSentChanged));

        private void ObserveGenericStreamingMessage(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadGenericStreamingMessage(packet.Body, out var method, out var data) == false
                || method != SimMessages.GenericStreamingGltfMaterialOverride)
            {
                return;
            }

            if (TryReadMaterialOverride(data, out var localId, out var faces) == false)
            {
                return;
            }

            var state = _materialOverrides.GetOrAdd((regionHandle, localId), static _ => new MaterialOverrideState());
            Interlocked.Increment(ref _overrideMessages);
            if (Interlocked.Exchange(ref state.RestoredFrom, null) is { } restored)
            {
                Interlocked.Increment(ref _overridesSentAgain);
                if (data.SequenceEqual(restored) == false)
                {
                    Interlocked.Increment(ref _overridesSentChanged);
                }
            }

            state.Apply(faces);
            // Persist the latest message with the object cache so a cache-hit object gets its override
            // back next session (llgltfmateriallist.cpp cacheFullUpdateGLTFOverride).
            _services.ObjectCache?.StoreMaterialOverride(regionHandle, localId, faces.Count > 0 ? data.ToArray() : null);
            var objectId = FindObjectIdForLocalId(localId, regionHandle);
            _events.TryWrite(state.GetEvent(regionHandle, localId, objectId)
                ?? new ObjectMaterialOverrideEvent(regionHandle, localId, objectId, Array.Empty<ObjectMaterialFaceOverride>()));
        }

        /// <summary>
        /// The merged override for one object, or null. Called for every object change while a region
        /// streams, so it is an O(1) local-id lookup and returns the same event instance until an override
        /// message changes the faces (or the object id resolves); callers compare it by reference to skip
        /// re-decoding unchanged face materials.
        /// </summary>
        public ObjectMaterialOverrideEvent? GetMaterialOverride(ulong regionHandle, uint localId)
        {
            if (_materialOverrides.TryGetValue((regionHandle, localId), out var state) == false)
            {
                return null;
            }

            return state.GetEvent(regionHandle, localId, FindObjectIdForLocalId(localId, regionHandle));
        }

        /// <summary>
        /// Drops the stored overrides of killed objects (LLViewerRegion::killCacheEntry erases the
        /// region's GLTF override copy, llviewerregion.cpp:1165), so a reused local id never inherits
        /// an old object's override and the table does not grow for the whole session.
        /// </summary>
        private void ForgetMaterialOverrides(Packet packet, ulong regionHandle)
        {
            if (_materialOverrides.IsEmpty || SimMessages.TryReadKilledObjectIds(packet.Body, out var localIds) == false)
            {
                return;
            }

            foreach (var localId in localIds)
            {
                _materialOverrides.TryRemove((regionHandle, localId), out _);
            }
        }

        /// <summary>
        /// Re-applies a persisted override to an object restored from the object cache
        /// (LLViewerRegion::applyCacheMiscExtras). Overrides received this session win.
        /// </summary>
        private void RestoreCachedMaterialOverride(ulong regionHandle, uint localId)
        {
            if (_materialOverrides.ContainsKey((regionHandle, localId))
                || _services.ObjectCache?.TryGetMaterialOverride(regionHandle, localId, out var message) != true
                || TryReadMaterialOverride(message, out var storedLocalId, out var faces) == false
                || storedLocalId != localId
                || faces.Count == 0)
            {
                return;
            }

            var state = _materialOverrides.GetOrAdd((regionHandle, localId), static _ => new MaterialOverrideState());
            state.RestoredFrom = message;
            state.Apply(faces);
            Interlocked.Increment(ref _overridesRestored);
        }

        /// <summary>Test seam: the number of stored override rows.</summary>
        internal int MaterialOverrideCount => _materialOverrides.Count;

        private Guid? FindObjectIdForLocalId(uint localId, ulong regionHandle)
        {
            return Objects.TryGetObjectByLocalId(regionHandle, localId, out var found) ? found.Id : null;
        }

        private sealed class MaterialOverrideState
        {
            private readonly object _gate = new();
            private readonly Dictionary<int, ObjectMaterialFaceOverride> _faces = [];
            private ObjectMaterialOverrideEvent? _event;

            /// <summary>The message from the object cache, until the simulator sends one of its own.</summary>
            public byte[]? RestoredFrom;

            /// <summary>The cached merged event; rebuilt only after <see cref="Apply"/> or when the object id resolves.</summary>
            public ObjectMaterialOverrideEvent? GetEvent(ulong regionHandle, uint localId, Guid? objectId)
            {
                lock (_gate)
                {
                    if (_faces.Count == 0)
                    {
                        return null;
                    }

                    if (_event is null || _event.ObjectId != objectId)
                    {
                        _event = new ObjectMaterialOverrideEvent(
                            regionHandle,
                            localId,
                            objectId,
                            Array.AsReadOnly(_faces.Values.OrderBy(face => face.Face).ToArray()));
                    }

                    return _event;
                }
            }

            public IReadOnlyList<ObjectMaterialFaceOverride> Apply(IReadOnlyList<ObjectMaterialFaceOverride> faces)
            {
                lock (_gate)
                {
                    _event = null;
                    var present = faces.Select(face => face.Face).ToHashSet();
                    foreach (var removed in _faces.Keys.Where(face => present.Contains(face) == false).ToArray())
                    {
                        _faces.Remove(removed);
                    }

                    foreach (var face in faces)
                    {
                        _faces[face.Face] = face;
                    }

                    return Array.AsReadOnly(_faces.Values.OrderBy(face => face.Face).ToArray());
                }
            }
        }

        // The viewer's LLGLTFMaterialList::applyOverrideMessage caps the face list at 45 entries.
        private const int MaxMaterialOverrideFaces = 45;

        private static bool TryReadMaterialOverride(ReadOnlySpan<byte> data, out uint localId, out IReadOnlyList<ObjectMaterialFaceOverride> faces)
        {
            localId = 0;
            faces = Array.Empty<ObjectMaterialFaceOverride>();
            if (LlsdNotation.TryRead(System.Text.Encoding.UTF8.GetString(data), out var value) == false
                || value is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("id") is not LlsdXml.Scalar<int> id
                || map.Entries.GetValueOrDefault("te") is not LlsdXml.Array facesArray
                || map.Entries.GetValueOrDefault("od") is not LlsdXml.Array overrides)
            {
                return false;
            }

            var count = Math.Min(Math.Min(facesArray.Items.Count, overrides.Items.Count), MaxMaterialOverrideFaces);
            var records = new List<ObjectMaterialFaceOverride>(count);
            for (var index = 0; index < count; index++)
            {
                if (facesArray.Items[index] is not LlsdXml.Scalar<int> face)
                {
                    return false;
                }

                // The viewer applies the override LLSD as a delta on a default material; an undefined ("!") entry
                // therefore means "reset this face to the material default".
                records.Add(ReadMaterialOverride(face.Data, overrides.Items[index] as LlsdXml.Map));
            }

            // LLSD has no unsigned integer, so a local id above 2^31 arrives negative (llgltfmateriallist.cpp:153).
            localId = unchecked((uint)id.Data);
            faces = records.AsReadOnly();
            return true;
        }

        /// <summary>Reads one LLGLTFMaterial::applyOverrideLLSD delta map; a null map is an empty override.</summary>
        private static ObjectMaterialFaceOverride ReadMaterialOverride(int face, LlsdXml.Map? overrideData)
        {
            return new ObjectMaterialFaceOverride(
                face,
                ReadUuids(overrideData, "tex"),
                ReadReals(overrideData, "bc"),
                ReadReals(overrideData, "ec"),
                ReadReal(overrideData, "mf"),
                ReadReal(overrideData, "rf"))
            {
                AlphaMode = overrideData?.Entries.GetValueOrDefault("am") is LlsdXml.Scalar<int> alphaMode
                    ? alphaMode.Data
                    : null,
                AlphaCutoff = ReadReal(overrideData, "ac"),
                DoubleSided = overrideData?.Entries.GetValueOrDefault("ds") is LlsdXml.Scalar<bool> doubleSided
                    ? doubleSided.Data
                    : null,
                TextureTransforms = ReadTextureTransforms(overrideData),
            };
        }

        /// <summary>
        /// GETs the region's four PBR terrain material overrides through ModifyRegion
        /// (LLPBRTerrainFeatures::queryRegionCoro, llpbrterrainfeatures.cpp:84-140). Each entry's Face is the terrain
        /// swatch index. A reply without success or with fewer than four overrides is rejected like the viewer does.
        /// </summary>
        internal Task<IReadOnlyList<ObjectMaterialFaceOverride>> GetTerrainMaterialOverridesAsync(CancellationToken token)
        {
            return GetTerrainMaterialOverridesCoreAsync(0, token);
        }

        /// <summary>
        /// Reads a connected region's terrain material overrides from that region's ModifyRegion capability.
        /// A neighbour region's document describes its own terrain PBR swatches.
        /// </summary>
        internal Task<IReadOnlyList<ObjectMaterialFaceOverride>> GetTerrainMaterialOverridesForRegionAsync(ulong regionHandle, CancellationToken token)
        {
            return GetTerrainMaterialOverridesCoreAsync(regionHandle, token);
        }

        private async Task<IReadOnlyList<ObjectMaterialFaceOverride>> GetTerrainMaterialOverridesCoreAsync(ulong regionHandle, CancellationToken token)
        {
            const int TerrainAssetCount = 4;
            // Handle 0 means the agent region; a child handle resolves that region's seeded grants.
            var reply = await SendRegionCapabilityAsync(
                regionHandle,
                "ModifyRegion",
                HttpMethod.Get,
                token,
                null,
                null,
                null,
                allowRedirect: true,
                regionUnavailable: () => new GridException(GridErrorCode.CapabilityNotGranted)).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("success") is not LlsdXml.Scalar<bool> { Data: true }
                || map.Entries.GetValueOrDefault("overrides") is not LlsdXml.Array overrides
                || overrides.Items.Count < TerrainAssetCount)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }

            var records = new ObjectMaterialFaceOverride[TerrainAssetCount];
            for (var index = 0; index < TerrainAssetCount; index++)
            {
                records[index] = ReadMaterialOverride(index, overrides.Items[index] as LlsdXml.Map);
            }

            return Array.AsReadOnly(records);
        }

        private static IReadOnlyList<Guid> ReadUuids(LlsdXml.Map? map, string key)
        {
            return map?.Entries.GetValueOrDefault(key) is LlsdXml.Array array
                ? Array.AsReadOnly(array.Items.Select(item => item is LlsdXml.Scalar<Guid> id ? id.Data : Guid.Empty).ToArray())
                : Array.Empty<Guid>();
        }

        private static IReadOnlyList<ObjectTextureTransformOverride> ReadTextureTransforms(LlsdXml.Map? map)
        {
            if (map?.Entries.GetValueOrDefault("ti") is not LlsdXml.Array array)
            {
                return Array.Empty<ObjectTextureTransformOverride>();
            }

            // LLGLTFMaterial::applyOverrideLLSD reads four texture-info slots and ignores any extras.
            var count = Math.Min(array.Items.Count, 4);
            var transforms = new ObjectTextureTransformOverride[count];
            for (var index = 0; index < count; index++)
            {
                var transform = array.Items[index] as LlsdXml.Map;
                transforms[index] = new ObjectTextureTransformOverride(ReadReals(transform, "o"), ReadReals(transform, "s"), ReadReal(transform, "r"));
            }

            return Array.AsReadOnly(transforms);
        }

        private static IReadOnlyList<double> ReadReals(LlsdXml.Map? map, string key)
        {
            if (map?.Entries.GetValueOrDefault(key) is not LlsdXml.Array array)
            {
                return Array.Empty<double>();
            }

            var values = new List<double>(array.Items.Count);
            foreach (var item in array.Items)
            {
                switch (item)
                {
                    case LlsdXml.Scalar<double> real:
                        values.Add(real.Data);
                        break;
                    case LlsdXml.Scalar<int> integer:
                        values.Add(integer.Data);
                        break;
                }
            }

            return values.AsReadOnly();
        }

        private static double? ReadReal(LlsdXml.Map? map, string key)
        {
            return map?.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                _ => null,
            };
        }
    }
}

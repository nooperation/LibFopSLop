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

    public sealed record ObjectMaterialOverrideEvent(ulong RegionHandle, uint LocalId, Guid? ObjectId,
        IReadOnlyList<ObjectMaterialFaceOverride> Faces) : ClientEvent;

    public sealed class ObjectMaterialException : Exception
    {
        public ObjectMaterialException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        public async Task SetMaterialOverrideAsync(Guid objectId, int face, string gltfJson, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            ArgumentNullException.ThrowIfNull(gltfJson);
            // A non-empty override must be a single JSON document; an empty string is the viewer's clear form.
            if (gltfJson.Length > 0)
            {
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(gltfJson);
                }
                catch (System.Text.Json.JsonException)
                {
                    throw new ObjectMaterialException("GltfJsonInvalid");
                }
            }

            await QueueMaterialUpdateAsync(objectId, face, gltfJson, token).ConfigureAwait(false);
        }

        public Task ClearMaterialOverrideAsync(Guid objectId, int face, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(face);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(face, 255);
            return QueueMaterialUpdateAsync(objectId, face, string.Empty, token);
        }

        private async Task QueueMaterialUpdateAsync(Guid objectId, int face, string gltfJson, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var update = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["object_id"] = new LlsdXml.Scalar<Guid>(objectId),
                ["side"] = new LlsdXml.Scalar<int>(face),
                ["gltf_json"] = new LlsdXml.Scalar<string>(gltfJson),
            };
            var body = new LlsdXml.Array([new LlsdXml.Map(update)]);
            try
            {
                await WithCapabilityRefreshAsync(context, async (grants, ct) =>
                {
                    await http.SendCapabilityLlsdAsync(grants, "ModifyMaterialParams", body, GridErrorCode.ObjectMediaRejected, ct).ConfigureAwait(false);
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
            var merged = state.Apply(faces);
            _events.TryWrite(new ObjectMaterialOverrideEvent(regionHandle, localId,
                FindObjectIdForLocalId(localId, regionHandle), merged));
        }

        public ObjectMaterialOverrideEvent? GetMaterialOverride(ulong regionHandle, uint localId)
        {
            if (_materialOverrides.TryGetValue((regionHandle, localId), out var state) == false)
            {
                return null;
            }

            var faces = state.Snapshot();
            return faces.Count == 0
                ? null
                : new ObjectMaterialOverrideEvent(regionHandle, localId, FindObjectIdForLocalId(localId, regionHandle), faces);
        }

        private Guid? FindObjectIdForLocalId(uint localId, ulong regionHandle)
        {
            foreach (var observed in Objects.GetObserved())
            {
                if (observed.LocalId == localId && observed.RegionHandle == regionHandle)
                {
                    return observed.Id;
                }
            }

            return null;
        }

        private sealed class MaterialOverrideState
        {
            private readonly object _gate = new();
            private readonly Dictionary<int, ObjectMaterialFaceOverride> _faces = [];

            public IReadOnlyList<ObjectMaterialFaceOverride> Apply(IReadOnlyList<ObjectMaterialFaceOverride> faces)
            {
                lock (_gate)
                {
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

            public IReadOnlyList<ObjectMaterialFaceOverride> Snapshot()
            {
                lock (_gate)
                {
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
                || id.Data < 0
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
                var overrideData = overrides.Items[index] as LlsdXml.Map;
                records.Add(new ObjectMaterialFaceOverride(face.Data, ReadUuids(overrideData, "tex"),
                    ReadReals(overrideData, "bc"), ReadReals(overrideData, "ec"),
                    ReadReal(overrideData, "mf"), ReadReal(overrideData, "rf"))
                {
                    AlphaMode = overrideData?.Entries.GetValueOrDefault("am") is LlsdXml.Scalar<int> alphaMode
                        ? alphaMode.Data
                        : null,
                    AlphaCutoff = ReadReal(overrideData, "ac"),
                    DoubleSided = overrideData?.Entries.GetValueOrDefault("ds") is LlsdXml.Scalar<bool> doubleSided
                        ? doubleSided.Data
                        : null,
                    TextureTransforms = ReadTextureTransforms(overrideData),
                });
            }

            localId = unchecked((uint)id.Data);
            faces = records.AsReadOnly();
            return true;
        }

        private static IReadOnlyList<Guid> ReadUuids(LlsdXml.Map? map, string key)
        {
            return map?.Entries.GetValueOrDefault(key) is LlsdXml.Array array
                ? Array.AsReadOnly(array.Items.OfType<LlsdXml.Scalar<Guid>>().Select(item => item.Data).ToArray())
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
                transforms[index] = new ObjectTextureTransformOverride(ReadReals(transform, "o"), ReadReals(transform, "s"),
                    ReadReal(transform, "r"));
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

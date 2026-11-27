using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One face's PBR override fields from the glTF material override stream.</summary>
    public sealed record ObjectMaterialFaceOverride(int Face, IReadOnlyList<Guid> Textures, IReadOnlyList<double> BaseColor,
        IReadOnlyList<double> EmissiveColor, double? MetallicFactor, double? RoughnessFactor);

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

        private void ObserveGenericStreamingMessage(Packet packet)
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

            _events.TryWrite(new ObjectMaterialOverrideEvent(_login!.RegionHandle, localId, FindObjectIdForLocalId(localId), faces));
        }

        private Guid? FindObjectIdForLocalId(uint localId)
        {
            foreach (var observed in Objects.GetObserved())
            {
                if (observed.LocalId == localId)
                {
                    return observed.Id;
                }
            }

            return null;
        }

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

            var count = Math.Min(facesArray.Items.Count, overrides.Items.Count);
            var records = new List<ObjectMaterialFaceOverride>(count);
            for (var index = 0; index < count; index++)
            {
                if (facesArray.Items[index] is not LlsdXml.Scalar<int> face || overrides.Items[index] is not LlsdXml.Map overrideData)
                {
                    return false;
                }

                records.Add(new ObjectMaterialFaceOverride(face.Data, ReadUuids(overrideData, "tex"),
                    ReadReals(overrideData, "bc"), ReadReals(overrideData, "ec"),
                    ReadReal(overrideData, "mf"), ReadReal(overrideData, "rf")));
            }

            localId = unchecked((uint)id.Data);
            faces = records.AsReadOnly();
            return true;
        }

        private static IReadOnlyList<Guid> ReadUuids(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) is LlsdXml.Array array
                ? Array.AsReadOnly(array.Items.OfType<LlsdXml.Scalar<Guid>>().Select(item => item.Data).ToArray())
                : Array.Empty<Guid>();
        }

        private static IReadOnlyList<double> ReadReals(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Array array)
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

        private static double? ReadReal(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<double> real => real.Data,
                LlsdXml.Scalar<int> integer => integer.Data,
                _ => null,
            };
        }
    }
}

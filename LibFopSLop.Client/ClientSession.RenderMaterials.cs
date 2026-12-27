using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// One legacy bluff (normal/specular) material from the RenderMaterials capability. Offsets, repeats and rotation
    /// are the viewer's float values; the wire form scales them by 10000 and rounds (llmaterial.cpp:335-440).
    /// </summary>
    public sealed record LegacyMaterial(
        Guid NormalMap,
        float NormalOffsetX,
        float NormalOffsetY,
        float NormalRepeatX,
        float NormalRepeatY,
        float NormalRotation,
        Guid SpecularMap,
        float SpecularOffsetX,
        float SpecularOffsetY,
        float SpecularRepeatX,
        float SpecularRepeatY,
        float SpecularRotation,
        byte SpecularRed,
        byte SpecularGreen,
        byte SpecularBlue,
        byte SpecularAlpha,
        int SpecularExponent,
        int EnvironmentIntensity,
        int DiffuseAlphaMode,
        int AlphaMaskCutoff)
    {
        public static LegacyMaterial Default { get; } = new(Guid.Empty, 0, 0, 1, 1, 0, Guid.Empty, 0, 0, 1, 1, 0, 255, 255, 255, 255, 51, 0, 1, 0);
    }

    /// <summary>One face's material change for the RenderMaterials PUT; a null material clears the face.</summary>
    /// <param name="RegionHandle">The object's region, which alone knows it by <paramref name="LocalId"/>; 0 for the agent's.</param>
    public sealed record LegacyFaceMaterialUpdate(uint LocalId, int Face, LegacyMaterial? Material, ulong RegionHandle = 0);

    internal sealed partial class ClientSession
    {
        private const float MaterialScale = 10000f;
        private readonly Lock _materialsPacingGate = new();
        private readonly Dictionary<ulong, TimeSpan> _materialsNextRequestAt = [];

        /// <summary>
        /// The viewer throttles RenderMaterials requests to RenderMaterialsRequestsPerSecond (llviewerregion.cpp:3800-3830).
        /// Pacing applies once the region's SimulatorFeatures document is known.
        /// </summary>
        private async Task PaceMaterialsRequestAsync(ulong regionHandle, CancellationToken token)
        {
            if (GetMaterialRegionFeatures(regionHandle) is not { } features)
            {
                return;
            }

            var rate = features.RenderMaterialsRequestsPerSecond > 0 ? features.RenderMaterialsRequestsPerSecond : 1f;
            var interval = TimeSpan.FromSeconds(1.0 / rate);
            TimeSpan wait;
            lock (_materialsPacingGate)
            {
                var now = Now;
                // Each region has its own throttle (materialsCapThrottled is a member of LLViewerRegion)
                var next = _materialsNextRequestAt.GetValueOrDefault(regionHandle);
                wait = next > now ? next - now : TimeSpan.Zero;
                _materialsNextRequestAt[regionHandle] = (now > next ? now : next) + interval;
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _services.Time, token).ConfigureAwait(false);
            }
        }

        private SimulatorFeatures? GetMaterialRegionFeatures(ulong regionHandle)
        {
            return regionHandle == 0 ? GetRegionFeatures() : GetSimulatorFeaturesForRegion(regionHandle);
        }

        /// <summary>
        /// The region to send to: 0 for the agent's, once its capabilities are there, or the neighbour's handle. A material
        /// is known only to the regions that hold an object with it, so each object's own region is asked (mGetQueue is
        /// keyed by region, llmaterialmgr.cpp:608-690).
        /// </summary>
        private async Task<ulong> ResolveMaterialRegionAsync(ulong regionHandle, CancellationToken token)
        {
            if (regionHandle != 0 && _neighbors.TryGetValue(regionHandle, out var link))
            {
                return link.Capabilities is not null ? regionHandle : throw new GridException(GridErrorCode.CapabilityNotGranted);
            }

            await WaitForRegionCapabilitiesAsync(token).ConfigureAwait(false);
            return regionHandle == 0 || _regionContext?.Movement.RegionHandle == regionHandle
                ? 0UL
                : throw new GridException(GridErrorCode.CapabilityNotGranted);
        }

        private Task<CapabilityResponse> SendMaterialsRequestAsync(ulong regionHandle, HttpMethod method, ReadOnlyMemory<byte>? body, CancellationToken token)
        {
            return SendRegionCapabilityAsync(
                regionHandle,
                "RenderMaterials",
                method,
                token,
                body,
                body is null ? null : LlsdXml.MediaType,
                null,
                regionUnavailable: () => new GridException(GridErrorCode.CapabilityNotGranted));
        }

        /// <summary>
        /// GETs every material the region knows (LLMaterialMgr::processGetAllQueueCoro, llmaterialmgr.cpp:804-860).
        /// </summary>
        /// <param name="regionHandle">0 for the agent's region.</param>
        internal async Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetAllLegacyMaterialsAsync(ulong regionHandle, CancellationToken token)
        {
            if (regionHandle != 0)
            {
                regionHandle = await ResolveMaterialRegionAsync(regionHandle, token).ConfigureAwait(false);
            }

            await PaceMaterialsRequestAsync(regionHandle, token).ConfigureAwait(false);
            var reply = await SendMaterialsRequestAsync(regionHandle, HttpMethod.Get, null, token).ConfigureAwait(false);
            return ReadLegacyMaterialResponse(reply.ReadLlsdXml(), reply.Status);
        }

        /// <summary>
        /// POSTs material ids to RenderMaterials and returns the matching definitions (LLMaterialMgr::processGetQueue,
        /// llmaterialmgr.cpp:608-690). The ids are sent as a zipped LLSD array of 16-byte binary values.
        /// </summary>
        internal async Task<IReadOnlyDictionary<Guid, LegacyMaterial>> GetLegacyMaterialsAsync(ulong regionHandle, IReadOnlyList<Guid> materialIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(materialIds);
            if (materialIds.Count == 0)
            {
                throw new ArgumentException("At least one material id is required.", nameof(materialIds));
            }

            var maximum = Math.Max(1, GetMaterialRegionFeatures(regionHandle)?.MaxMaterialsPerTransaction ?? 50);
            if (materialIds.Count > maximum)
            {
                throw new ArgumentOutOfRangeException(nameof(materialIds), materialIds.Count, $"The region accepts at most {maximum} materials per transaction.");
            }

            // LLMaterialMgr::processGetQueue leaves a region's queue alone until capabilitiesReceived
            // (llmaterialmgr.cpp:631). Failing here instead lost the materials of every object a new simulator sent
            // between a crossing and its capabilities: a few hundred requests per crossing, each remembered as "none".
            // The same goes for a request that the old region's end cuts off.
            var rows = materialIds
                .Select(id => (LlsdXml.Value)new LlsdXml.Scalar<ReadOnlyMemory<byte>>(MaterialIdBytes(id)))
                .ToArray();
            var payload = LlsdZip.Pack(new LlsdXml.Array(rows));
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["Zipped"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(payload),
            });
            var content = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            for (var attempt = 1; ; attempt++)
            {
                var target = await ResolveMaterialRegionAsync(regionHandle, token).ConfigureAwait(false);
                await PaceMaterialsRequestAsync(target, token).ConfigureAwait(false);
                var context = _regionContext;
                try
                {
                    var reply = await SendMaterialsRequestAsync(target, HttpMethod.Post, content, token).ConfigureAwait(false);
                    return ReadLegacyMaterialResponse(reply.ReadLlsdXml(), reply.Status);
                }
                catch (Exception error) when (error is OperationCanceledException or InvalidOperationException && attempt < 3
                    && (context is null || context.Token.IsCancellationRequested) && token.IsCancellationRequested == false && _stopToken.IsCancellationRequested == false)
                {
                }
            }
        }

        /// <summary>
        /// PUTs face material changes to RenderMaterials (LLMaterialMgr::processPutQueue, llmaterialmgr.cpp:894-990):
        /// a zipped {"FullMaterialsPerFace":[{"Face", "ID", "Material"?}]} document. A null material clears the face.
        /// </summary>
        internal async Task SetLegacyFaceMaterialsAsync(IReadOnlyList<LegacyFaceMaterialUpdate> updates, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(updates);
            if (updates.Count == 0)
            {
                throw new ArgumentException("At least one face update is required.", nameof(updates));
            }

            var regionHandle = updates[0].RegionHandle;
            if (updates.Any(update => update.RegionHandle != regionHandle))
            {
                throw new ArgumentException("All faces of one request must be in the same region.", nameof(updates));
            }

            var maximum = Math.Max(1, GetMaterialRegionFeatures(regionHandle)?.MaxMaterialsPerTransaction ?? 50);
            if (updates.Count > maximum)
            {
                throw new ArgumentOutOfRangeException(nameof(updates), updates.Count, $"The region accepts at most {maximum} faces per transaction.");
            }

            var rows = new LlsdXml.Value[updates.Count];
            for (var index = 0; index < updates.Count; index++)
            {
                var update = updates[index];
                ArgumentOutOfRangeException.ThrowIfZero(update.LocalId);
                if (update.Face is < 0 or > 255)
                {
                    throw new ArgumentOutOfRangeException(nameof(updates), update.Face, "A face index must be within 0-255.");
                }

                var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["Face"] = new LlsdXml.Scalar<int>(update.Face),
                    ["ID"] = new LlsdXml.Scalar<int>(checked((int)update.LocalId)),
                };
                if (update.Material is not null)
                {
                    fields["Material"] = WriteLegacyMaterial(update.Material);
                }

                rows[index] = new LlsdXml.Map(fields);
            }

            var document = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["FullMaterialsPerFace"] = new LlsdXml.Array(rows),
            });
            var payload = LlsdZip.Pack(document);
            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["Zipped"] = new LlsdXml.Scalar<ReadOnlyMemory<byte>>(payload),
            });
            if (regionHandle != 0)
            {
                regionHandle = await ResolveMaterialRegionAsync(regionHandle, token).ConfigureAwait(false);
            }

            await PaceMaterialsRequestAsync(regionHandle, token).ConfigureAwait(false);
            var reply = await SendMaterialsRequestAsync(regionHandle, HttpMethod.Put, System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(body)), token).ConfigureAwait(false);
            if (reply.Status is < 200 or >= 300)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, reply.Status);
            }
        }

        private static IReadOnlyDictionary<Guid, LegacyMaterial> ReadLegacyMaterialResponse(LlsdXml.Value content, int status)
        {
            if (content is not LlsdXml.Map map
                || map.Entries.GetValueOrDefault("Zipped") is not LlsdXml.Scalar<ReadOnlyMemory<byte>> zipped)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }

            LlsdXml.Value unpacked;
            try
            {
                unpacked = LlsdZip.Unpack(zipped.Data.Span);
            }
            catch (LlsdBinary.ParseException)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }

            if (unpacked is not LlsdXml.Array rows)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }

            var materials = new Dictionary<Guid, LegacyMaterial>(rows.Items.Count);
            foreach (var row in rows.Items)
            {
                if (row is not LlsdXml.Map entry
                    || ReadMaterialId(entry.Entries.GetValueOrDefault("ID")) is not { } id
                    || entry.Entries.GetValueOrDefault("Material") is not LlsdXml.Map material)
                {
                    continue;
                }

                materials[id] = ReadLegacyMaterial(material);
            }

            return materials;
        }

        private static Guid? ReadMaterialId(LlsdXml.Value? value)
        {
            return value switch
            {
                LlsdXml.Scalar<ReadOnlyMemory<byte>> binary when binary.Data.Length == 16
                    => new Guid(binary.Data.Span, bigEndian: true),
                LlsdXml.Scalar<Guid> uuid when uuid.Data != Guid.Empty => uuid.Data,
                _ => null,
            };
        }

        private static byte[] MaterialIdBytes(Guid id)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            var bytes = new byte[16];
            id.TryWriteBytes(bytes, bigEndian: true, out _);
            return bytes;
        }

        private static LegacyMaterial ReadLegacyMaterial(LlsdXml.Map map)
        {
            int Scaled(string key, int fallback = 0)
            {
                return map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<int> number ? number.Data : fallback;
            }

            byte Color(int index)
            {
                return map.Entries.GetValueOrDefault("SpecColor") is LlsdXml.Array colors
                    && index < colors.Items.Count
                    && colors.Items[index] is LlsdXml.Scalar<int> component
                    ? (byte)Math.Clamp(component.Data, 0, 255)
                    : (byte)255;
            }

            return new LegacyMaterial(
                ReadMaterialUuid(map, "NormMap"),
                Scaled("NormOffsetX") / MaterialScale,
                Scaled("NormOffsetY") / MaterialScale,
                Scaled("NormRepeatX", 10000) / MaterialScale,
                Scaled("NormRepeatY", 10000) / MaterialScale,
                Scaled("NormRotation") / MaterialScale,
                ReadMaterialUuid(map, "SpecMap"),
                Scaled("SpecOffsetX") / MaterialScale,
                Scaled("SpecOffsetY") / MaterialScale,
                Scaled("SpecRepeatX", 10000) / MaterialScale,
                Scaled("SpecRepeatY", 10000) / MaterialScale,
                Scaled("SpecRotation") / MaterialScale,
                Color(0), Color(1), Color(2), Color(3),
                Scaled("SpecExp", 51),
                Scaled("EnvIntensity"),
                Scaled("DiffuseAlphaMode", 1),
                Scaled("AlphaMaskCutoff"));
        }

        private static Guid ReadMaterialUuid(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<Guid> uuid => uuid.Data,
                LlsdXml.Scalar<ReadOnlyMemory<byte>> binary when binary.Data.Length == 16
                    => new Guid(binary.Data.Span, bigEndian: true),
                LlsdXml.Scalar<string> text when Guid.TryParseExact(text.Data, "D", out var parsed) == true => parsed,
                _ => Guid.Empty,
            };
        }

        private static LlsdXml.Map WriteLegacyMaterial(LegacyMaterial material)
        {
            static int Scaled(float value)
            {
                return checked((int)MathF.Round(value * MaterialScale, MidpointRounding.AwayFromZero));
            }

            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["NormMap"] = new LlsdXml.Scalar<Guid>(material.NormalMap),
                ["NormOffsetX"] = new LlsdXml.Scalar<int>(Scaled(material.NormalOffsetX)),
                ["NormOffsetY"] = new LlsdXml.Scalar<int>(Scaled(material.NormalOffsetY)),
                ["NormRepeatX"] = new LlsdXml.Scalar<int>(Scaled(material.NormalRepeatX)),
                ["NormRepeatY"] = new LlsdXml.Scalar<int>(Scaled(material.NormalRepeatY)),
                ["NormRotation"] = new LlsdXml.Scalar<int>(Scaled(material.NormalRotation)),
                ["SpecMap"] = new LlsdXml.Scalar<Guid>(material.SpecularMap),
                ["SpecOffsetX"] = new LlsdXml.Scalar<int>(Scaled(material.SpecularOffsetX)),
                ["SpecOffsetY"] = new LlsdXml.Scalar<int>(Scaled(material.SpecularOffsetY)),
                ["SpecRepeatX"] = new LlsdXml.Scalar<int>(Scaled(material.SpecularRepeatX)),
                ["SpecRepeatY"] = new LlsdXml.Scalar<int>(Scaled(material.SpecularRepeatY)),
                ["SpecRotation"] = new LlsdXml.Scalar<int>(Scaled(material.SpecularRotation)),
                ["SpecColor"] = new LlsdXml.Array([
                    new LlsdXml.Scalar<int>(material.SpecularRed),
                    new LlsdXml.Scalar<int>(material.SpecularGreen),
                    new LlsdXml.Scalar<int>(material.SpecularBlue),
                    new LlsdXml.Scalar<int>(material.SpecularAlpha),
                ]),
                ["SpecExp"] = new LlsdXml.Scalar<int>(material.SpecularExponent),
                ["EnvIntensity"] = new LlsdXml.Scalar<int>(material.EnvironmentIntensity),
                ["DiffuseAlphaMode"] = new LlsdXml.Scalar<int>(material.DiffuseAlphaMode),
                ["AlphaMaskCutoff"] = new LlsdXml.Scalar<int>(material.AlphaMaskCutoff),
            });
        }
    }
}

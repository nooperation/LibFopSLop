using System.Text;
using System.Xml;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>Server-computed resource weights for one object from the GetObjectCost capability.</summary>
    public sealed record ServerObjectCost(Guid ObjectId, float ResourceCost, float LinkedSetResourceCost, float PhysicsCost, float LinkedSetPhysicsCost);

    /// <summary>
    /// One requested object's outcome from GetObjectCost. The viewer reports every requested id as failed when the
    /// answer carries an application error and reports a failure for an id missing from a successful answer
    /// (llviewerobjectlist.cpp:1096-1139).
    /// </summary>
    public sealed record ObjectCostFetch(Guid ObjectId, ServerObjectCost? Cost, string? ErrorIdentifier, string? ErrorMessage)
    {
        public bool Succeeded => Cost is not null;
    }

    internal sealed record CapabilityError(string? Identifier, string? Message);

    /// <summary>The selected-roots or selected-prims totals from the ResourceCostSelected capability.</summary>
    public sealed record SelectionCost(float Physics, float Streaming, float Simulation);

    public sealed partial class GridHttp
    {
        /// <summary>Reads the server weights for several objects with GetObjectCost, keyed by the requested ids.</summary>
        public async Task<IReadOnlyList<ServerObjectCost>> GetObjectCostsAsync(RegionCapabilities grants, IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            var rows = await GetObjectCostResultsAsync(grants, objectIds, token).ConfigureAwait(false);
            return rows.Where(row => row.Cost is not null).Select(row => row.Cost!).ToArray();
        }

        /// <summary>
        /// Reads the server weights per requested id. Application-level errors and ids missing from the answer are
        /// reported as failed rows, as the viewer does, instead of aborting the whole request.
        /// </summary>
        public async Task<IReadOnlyList<ObjectCostFetch>> GetObjectCostResultsAsync(RegionCapabilities grants, IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object id is required.", nameof(objectIds));
            }

            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["object_ids"] = new LlsdXml.Array(objectIds.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray()),
            });
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
            var response = await SendCapabilityAsync(grants, "GetObjectCost", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            LlsdXml.Map? map = null;
            if (response.Status is >= 200 and <= 299 && response.Body.Length > 0)
            {
                try
                {
                    map = response.ReadLlsdXml() as LlsdXml.Map;
                }
                catch (XmlException)
                {
                    map = null;
                }
            }

            var error = map is null ? null : ReadCapabilityError(map);
            if (response.Status is < 200 or > 299 || map is null || error is not null)
            {
                return objectIds
                    .Select(id => new ObjectCostFetch(id, null, error?.Identifier ?? "ObjectCostFetchFailure", error?.Message))
                    .ToArray();
            }

            var rows = new List<ObjectCostFetch>(objectIds.Count);
            foreach (var objectId in objectIds)
            {
                if (Field(map, objectId.ToString("D")) is not LlsdXml.Map row)
                {
                    rows.Add(new ObjectCostFetch(objectId, null, "ObjectCostDataMissing", null));
                    continue;
                }

                rows.Add(new ObjectCostFetch(
                    objectId,
                    new ServerObjectCost(
                        objectId,
                        Real(row, "resource_cost"),
                        Real(row, "linked_set_resource_cost"),
                        Real(row, "physics_cost"),
                        Real(row, "linked_set_physics_cost")),
                    null,
                    null));
            }

            return rows;
        }

        internal static CapabilityError? ReadCapabilityError(LlsdXml.Map map)
        {
            if (Field(map, "error") is not LlsdXml.Map error)
            {
                return null;
            }

            return new CapabilityError(Text(error, "identifier"), Text(error, "message"));
        }

        /// <summary>
        /// Reads the server totals for a selection with ResourceCostSelected. The viewer sends roots for a whole linkset
        /// and prims when it wants per-prim accounting; the answer carries physics, streaming and simulation totals.
        /// </summary>
        public async Task<SelectionCost> GetSelectionCostAsync(RegionCapabilities grants, IReadOnlyList<Guid> objectIds, bool roots, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object id is required.", nameof(objectIds));
            }

            var key = roots ? "selected_roots" : "selected_prims";
            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                [key] = new LlsdXml.Array(objectIds.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray()),
            });
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
            var response = await SendCapabilityAsync(grants, "ResourceCostSelected", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map || Field(map, "selected") is not LlsdXml.Map selected)
            {
                throw InvalidCapability(response.Status);
            }

            return new SelectionCost(Real(selected, "physics"), Real(selected, "streaming"), Real(selected, "simulation"));
        }

        /// <summary>
        /// LLSD::asReal, as the viewer reads every cost field (llviewerobjectlist.cpp:1128-1131): integers and booleans
        /// convert, strings parse, and a missing or non-numeric value reads as 0 instead of failing the whole answer.
        /// </summary>
        private static float Real(LlsdXml.Map map, string key)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<double> real => (float)real.Data,
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<bool> flag => flag.Data ? 1f : 0f,
                LlsdXml.Scalar<string> text when float.TryParse(
                    text.Data,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsed) => parsed,
                _ => 0f,
            };
        }
    }
}

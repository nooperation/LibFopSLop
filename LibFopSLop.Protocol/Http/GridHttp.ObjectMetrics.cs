using System.Text;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>Server-computed resource weights for one object from the GetObjectCost capability.</summary>
    public sealed record ServerObjectCost(Guid ObjectId, float ResourceCost, float LinkedSetResourceCost, float PhysicsCost, float LinkedSetPhysicsCost);

    /// <summary>The selected-roots or selected-prims totals from the ResourceCostSelected capability.</summary>
    public sealed record SelectionCost(float Physics, float Streaming, float Simulation);

    public sealed partial class GridHttp
    {
        /// <summary>Reads the server weights for several objects with GetObjectCost, keyed by the requested ids.</summary>
        public async Task<IReadOnlyList<ServerObjectCost>> GetObjectCostsAsync(RegionCapabilities grants, IReadOnlyList<Guid> objectIds, CancellationToken token)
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
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            if (Field(map, "error") is not null)
            {
                throw new GridException(GridErrorCode.ObjectCostRequestRejected, response.Status);
            }

            var rows = new List<ServerObjectCost>(objectIds.Count);
            foreach (var objectId in objectIds)
            {
                if (Field(map, objectId.ToString("D")) is not LlsdXml.Map row)
                {
                    continue;
                }

                rows.Add(new ServerObjectCost(objectId, Real(row, "resource_cost", response.Status), Real(row, "linked_set_resource_cost", response.Status),
                    Real(row, "physics_cost", response.Status), Real(row, "linked_set_physics_cost", response.Status)));
            }

            return rows;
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

            return new SelectionCost(Real(selected, "physics", response.Status), Real(selected, "streaming", response.Status),
                Real(selected, "simulation", response.Status));
        }

        private static float Real(LlsdXml.Map map, string key, int status)
        {
            return Field(map, key) switch
            {
                LlsdXml.Scalar<double> real => (float)real.Data,
                LlsdXml.Scalar<int> number => number.Data,
                _ => throw new GridException(GridErrorCode.InvalidCapabilityResponse, status),
            };
        }
    }
}
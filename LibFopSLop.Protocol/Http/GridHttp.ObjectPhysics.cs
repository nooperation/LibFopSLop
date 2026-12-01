using System.Text;
using System.Xml;

namespace LibFopSLop.Protocol.Http
{
    public sealed record ObjectPhysicsData(byte ShapeType, float? Density, float? Friction, float? Restitution, float? GravityMultiplier);

    /// <summary>
    /// One requested object's outcome from GetObjectPhysicsData. The viewer reports a failure for every requested id
    /// when the answer carries an application error or a status failure, and for an id that is missing from a
    /// successful answer (llviewerobjectlist.cpp:1222-1276).
    /// </summary>
    public sealed record ObjectPhysicsFetch(Guid ObjectId, ObjectPhysicsData? Data, string? ErrorIdentifier, string? ErrorMessage)
    {
        public bool Succeeded => Data is not null;
    }

    public sealed partial class GridHttp
    {
        /// <summary>The viewer's per-request physics batch limit (llviewerobjectlist.cpp:91).</summary>
        public const int MaxPhysicsRequestIds = 256;

        public async Task<ObjectPhysicsData> GetObjectPhysicsAsync(RegionCapabilities grants, Guid objectId, CancellationToken token)
        {
            var rows = await GetObjectPhysicsResultsAsync(grants, [objectId], token).ConfigureAwait(false);
            var row = rows.Single();
            if (row.Data is null)
            {
                throw new GridException(GridErrorCode.ObjectPhysicsRequestRejected);
            }

            return row.Data;
        }

        /// <summary>
        /// Reads physics flags for the requested ids, splitting the work into the viewer's 256-id requests.
        /// Application errors and missing rows are reported per id instead of aborting the whole batch.
        /// </summary>
        public async Task<IReadOnlyList<ObjectPhysicsFetch>> GetObjectPhysicsResultsAsync(RegionCapabilities grants, IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(objectIds);
            if (objectIds.Count == 0)
            {
                throw new ArgumentException("At least one object id is required.", nameof(objectIds));
            }

            var results = new List<ObjectPhysicsFetch>(objectIds.Count);
            foreach (var batch in Chunk(objectIds, MaxPhysicsRequestIds))
            {
                var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["object_ids"] = new LlsdXml.Array(batch.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray()),
                });
                var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
                var response = await SendCapabilityAsync(grants, "GetObjectPhysicsData", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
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
                    foreach (var objectId in batch)
                    {
                        results.Add(new ObjectPhysicsFetch(objectId, null, error?.Identifier ?? "ObjectPhysicsFetchFailure", error?.Message));
                    }

                    continue;
                }

                foreach (var objectId in batch)
                {
                    var value = Field(map, objectId.ToString("D"));
                    if (value is null)
                    {
                        results.Add(new ObjectPhysicsFetch(objectId, null, "PhysicsDataMissing", null));
                        continue;
                    }

                    results.Add(new ObjectPhysicsFetch(objectId, ReadObjectPhysicsData(value, response.Status), null, null));
                }
            }

            return results;
        }

        internal static ObjectPhysicsData ReadObjectPhysicsData(LlsdXml.Value? value, int? status)
        {
            if (value is not LlsdXml.Map map || Field(map, "PhysicsShapeType") is not LlsdXml.Scalar<int> { Data: >= 0 and <= 2 } shape)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }
            return new ObjectPhysicsData(
                (byte)shape.Data,
                PhysicsReal(map, "Density", status),
                PhysicsReal(map, "Friction", status),
                PhysicsReal(map, "Restitution", status),
                PhysicsReal(map, "GravityMultiplier", status));
        }

        private static IEnumerable<IReadOnlyList<T>> Chunk<T>(IReadOnlyList<T> values, int size)
        {
            for (var index = 0; index < values.Count; index += size)
            {
                yield return values.Skip(index).Take(size).ToArray();
            }
        }

        private static float? PhysicsReal(LlsdXml.Map map, string field, int? status)
        {
            var value = Field(map, field);
            if (value is null or LlsdXml.Undefined)
            {
                return null;
            }
            var real = value switch
            {
                LlsdXml.Scalar<double> number => (float)number.Data,
                LlsdXml.Scalar<int> number => number.Data,
                _ => float.NaN,
            };
            if (float.IsFinite(real) == false)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }
            return real;
        }
    }
}

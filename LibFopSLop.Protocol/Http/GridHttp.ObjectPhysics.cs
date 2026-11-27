using System.Text;

namespace LibFopSLop.Protocol.Http
{
    public sealed record ObjectPhysicsData(byte ShapeType, float? Density, float? Friction, float? Restitution, float? GravityMultiplier);

    public sealed partial class GridHttp
    {
        public async Task<ObjectPhysicsData> GetObjectPhysicsAsync(RegionCapabilities grants, Guid objectId, CancellationToken token)
        {
            var request = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["object_ids"] = new LlsdXml.Array([new LlsdXml.Scalar<Guid>(objectId)]),
            });
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(request));
            var response = await SendCapabilityAsync(grants, "GetObjectPhysicsData", HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }
            if (Field(map, "error") is not null)
            {
                throw new GridException(GridErrorCode.ObjectPhysicsRequestRejected, response.Status);
            }
            return ReadObjectPhysicsData(Field(map, objectId.ToString("D")), response.Status);
        }

        internal static ObjectPhysicsData ReadObjectPhysicsData(LlsdXml.Value? value, int? status)
        {
            if (value is not LlsdXml.Map map || Field(map, "PhysicsShapeType") is not LlsdXml.Scalar<int> { Data: >= 0 and <= 2 } shape)
            {
                throw new GridException(GridErrorCode.InvalidCapabilityResponse, status);
            }
            return new ObjectPhysicsData((byte)shape.Data, PhysicsReal(map, "Density", status), PhysicsReal(map, "Friction", status),
                PhysicsReal(map, "Restitution", status), PhysicsReal(map, "GravityMultiplier", status));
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

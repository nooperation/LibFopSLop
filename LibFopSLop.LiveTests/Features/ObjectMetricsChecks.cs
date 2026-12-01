using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectMetricsChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var rezPosition = location.Position + new Vector3(2, 0, 0);
            var created = await owner.Objects.CreateAsync(new ObjectCreation(rezPosition - new Vector3(0, 0, 10))
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = rezPosition + new Vector3(0, 0, 2),
            }, token);

            try
            {
                var costs = await owner.Objects.GetServerCostsAsync([created.Id], token);
                var cost = costs.SingleOrDefault(row => row.ObjectId == created.Id)
                    ?? throw new LiveCheckException("ObjectCostMissing");
                if (cost.ResourceCost <= 0 || cost.LinkedSetResourceCost <= 0 || cost.PhysicsCost <= 0 || cost.LinkedSetPhysicsCost <= 0)
                {
                    throw new LiveCheckException("ObjectCostUnexpected");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-metrics",
                    code = "ObjectCostReceived",
                    resource = cost.ResourceCost,
                    linkedSetResource = cost.LinkedSetResourceCost,
                    physics = cost.PhysicsCost,
                    linkedSetPhysics = cost.LinkedSetPhysicsCost,
                }));

                var physics = await owner.Objects.GetPhysicsAsync(created.Id, token);
                var shape = physics
                    ?? throw new LiveCheckException("ObjectPhysicsDataMissing");
                if ((int)shape.ShapeType is < 0 or > 2 || shape.Density is null || shape.Friction is null || shape.Restitution is null || shape.GravityMultiplier is null)
                {
                    throw new LiveCheckException("ObjectPhysicsDataUnexpected");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-metrics",
                    code = "ObjectPhysicsDataReceived",
                    shapeType = shape.ShapeType,
                    density = shape.Density,
                    friction = shape.Friction,
                    restitution = shape.Restitution,
                    gravityMultiplier = shape.GravityMultiplier,
                }));

                var selection = await owner.Objects.GetSelectionCostAsync([created.Id], roots: true, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-metrics",
                    code = "SelectionCostReceived",
                    physics = selection.Physics,
                    streaming = selection.Streaming,
                    simulation = selection.Simulation,
                }));
                // The capability answers with physics, streaming and simulation totals plus an unread prim_equiv.
                if (selection.Physics <= 0 || selection.Streaming <= 0 || selection.Simulation <= 0)
                {
                    throw new LiveCheckException("SelectionCostUnexpected");
                }
            }
            finally
            {
                await owner.Objects.DeleteAsync(created.Id, token);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-metrics", code = "MetricsObjectRemoved" }));
        }
    }
}

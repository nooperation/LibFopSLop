using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectShapeParameterChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            var original = before.Shape ?? throw new LiveCheckException("ObjectShapeParametersUnavailable");
            var changed = original with { ProfileHollow = 2500, PathTwist = 30 };
            var confirmed = await owner.Objects.SetShapeParametersAsync(objectId, changed, token);
            if (confirmed.Shape != changed)
            {
                throw new LiveCheckException("ObjectShapeParametersOwnerReadbackMismatch");
            }

            var observed = await observer.Objects.GetStateAsync(objectId, token);
            if (observed.Shape != changed)
            {
                throw new LiveCheckException("ObjectShapeParametersObserverReadbackMismatch");
            }

            var restored = await owner.Objects.SetShapeParametersAsync(objectId, original, token);
            if (restored.Shape != original)
            {
                throw new LiveCheckException("ObjectShapeParametersRestoreMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-shape-parameters",
                code = "CustomHollowAndTwistConfirmedByBothBotsAndRestored",
                objectId,
                profileHollow = changed.ProfileHollow,
                pathTwist = changed.PathTwist,
            }));

            if (before.Position is not { } origin)
            {
                throw new LiveCheckException("ObjectShapeOriginUnavailable");
            }

            var created = new List<Guid>();
            try
            {
                PrimitiveKind[] kinds =
                [
                    PrimitiveKind.Prism, PrimitiveKind.Pyramid, PrimitiveKind.Tetrahedron,
                    PrimitiveKind.CylinderHemi, PrimitiveKind.Cone, PrimitiveKind.ConeHemi,
                    PrimitiveKind.SphereHemi, PrimitiveKind.Tube, PrimitiveKind.Ring,
                ];
                foreach (var (kind, index) in kinds.Select((kind, index) => (kind, index)))
                {
                    var near = origin + new Vector3(1 + index, 0, 0);
                    var cube = await owner.Objects.CreateAsync(new ObjectCreation(near - new Vector3(0, 0, 10))
                    {
                        Kind = kind,
                        Placement = ObjectPlacement.Raycast,
                        RayStart = near + new Vector3(0, 0, 2),
                    }, token);
                    created.Add(cube.Id);
                    if (cube.Kind != kind)
                    {
                        throw new LiveCheckException($"CreateKindOwnerReadbackMismatch:{kind}:observed={cube.Kind?.ToString() ?? "Custom"}:shape={cube.Shape}");
                    }

                    var peer = await observer.Objects.GetStateAsync(cube.Id, token);
                    if (peer.Kind != kind)
                    {
                        throw new LiveCheckException("CreateKindObserverReadbackMismatch:" + kind);
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-shape-parameters",
                        code = "CreateKindConfirmedByBothBots",
                        shape = kind.ToString(),
                        objectId = cube.Id,
                    }));
                }
            }
            finally
            {
                foreach (var id in created)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await owner.Objects.DeleteAsync(id, cleanup.Token);
                }

                if (created.Count > 0)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-shape-parameters",
                        code = "CreatedShapeObjectsRemoved",
                        count = created.Count,
                    }));
                }
            }
        }
    }
}

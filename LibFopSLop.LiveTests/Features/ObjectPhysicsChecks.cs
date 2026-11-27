using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectPhysicsChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var original = await owner.Objects.GetPhysicsAsync(objectId, token);
            if (original.Density is not { } density || original.Friction is not { } friction || original.Restitution is not { } restitution || original.GravityMultiplier is not { } gravity)
            {
                throw new LiveCheckException("PhysicsMaterialReadbackUnavailable");
            }
            var state = await observer.Objects.GetStateAsync(objectId, token);
            var originalMaterial = state.Material ?? throw new LiveCheckException("ObjectMaterialUnavailable");
            var flags = state.Flags & (ObjectFlags.Physics | ObjectFlags.Phantom | ObjectFlags.Temporary);
            using var events = observer.Subscribe<ObjectPhysicsPropertiesChangedEvent>();
            var changes = new[]
            {
                new ObjectPhysicsChange(Friction: 0.65f),
                new ObjectPhysicsChange(Density: 2000),
                new ObjectPhysicsChange(Restitution: 0.35f),
                new ObjectPhysicsChange(GravityMultiplier: 0.8f),
                new ObjectPhysicsChange(ShapeType: ObjectPhysicsShapeType.ConvexHull),
            };
            foreach (var change in changes)
            {
                var expected = await owner.Objects.SetPhysicsAsync(objectId, change, token);
                var actual = await observer.Objects.GetPhysicsAsync(objectId, token);
                if (expected != actual)
                {
                    throw new LiveCheckException("ObserverPhysicsMaterialMismatch");
                }
                var seen = await observer.Objects.GetStateAsync(objectId, token);
                if ((seen.Flags & (ObjectFlags.Physics | ObjectFlags.Phantom | ObjectFlags.Temporary)) != flags)
                {
                    throw new LiveCheckException("ObserverPhysicsBehaviorChanged");
                }
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                var confirmed = false;
                await foreach (var update in events.ReadAllAsync(stop.Token))
                {
                    if (update.Physics == actual)
                    {
                        confirmed = true;
                        break;
                    }
                }
                if (confirmed == false)
                {
                    throw new LiveCheckException("ObserverPhysicsEventUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-physics",
                    code = "ObserverMaterialFlagsAndTypedReadbackConfirmed",
                    shape = actual.ShapeType.ToString(),
                    actual.Density,
                    actual.Friction,
                    actual.Restitution,
                    actual.GravityMultiplier,
                }));
            }
            var beforeMaterial = await owner.Objects.GetPhysicsAsync(objectId, token);
            var beforeMaterialState = await observer.Objects.GetStateAsync(objectId, token);
            await owner.Objects.SetMaterialAsync(objectId, ObjectMaterial.Metal, token);
            var metalState = await observer.Objects.GetStateAsync(objectId, token);
            var metalPhysics = await observer.Objects.GetPhysicsAsync(objectId, token);
            if (metalState.Material != ObjectMaterial.Metal || metalState.MaterialFlags != beforeMaterialState.MaterialFlags
                || metalPhysics.ShapeType != beforeMaterial.ShapeType || metalPhysics != await owner.Objects.GetPhysicsAsync(objectId, token))
            {
                throw new LiveCheckException("ObserverLegacyMaterialReadbackMismatch");
            }
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-physics", code = "LegacyMaterialPhysicsReadbackConfirmed", metalPhysics.Density, metalPhysics.Friction, metalPhysics.Restitution, metalPhysics.GravityMultiplier }));
            await owner.Objects.SetMaterialAsync(objectId, originalMaterial, token);
            var restoredMaterialState = await observer.Objects.GetStateAsync(objectId, token);
            var restoredMaterialPhysics = await observer.Objects.GetPhysicsAsync(objectId, token);
            if (restoredMaterialState.Material != originalMaterial || restoredMaterialState.MaterialFlags != beforeMaterialState.MaterialFlags
                || restoredMaterialPhysics.ShapeType != beforeMaterial.ShapeType || restoredMaterialPhysics != await owner.Objects.GetPhysicsAsync(objectId, token))
            {
                throw new LiveCheckException("ObserverLegacyMaterialRestoreMismatch");
            }
            await owner.Objects.SetPhysicsAsync(objectId, new ObjectPhysicsChange(original.ShapeType, density, friction, restitution, gravity), token);
            if (await observer.Objects.GetPhysicsAsync(objectId, token) != original || await owner.Objects.GetPhysicsAsync(objectId, token) != original)
            {
                throw new LiveCheckException("PhysicsMaterialRestoreUnconfirmed");
            }
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-physics", code = "MaterialFlagsPreservedAndOriginalPhysicsRestored" }));
        }
    }
}

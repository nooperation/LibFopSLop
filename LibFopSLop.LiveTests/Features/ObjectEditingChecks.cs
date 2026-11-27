using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectEditingChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient observer, Guid id, CancellationToken token)
        {
            var original = await first.Objects.GetStateAsync(id, token);
            if (original.Position is not { } position || original.Rotation is not { } rotation || original.Scale is not { } scale)
            {
                throw new LiveCheckException("ObjectTransformUnavailable");
            }

            await CheckAsync(first, observer, id, new ObjectTransform(Position: position + Vector3.UnitX), "Position", token);
            await CheckAsync(first, observer, id, new ObjectTransform(Rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4)), "Rotation", token);
            await CheckAsync(first, observer, id, new ObjectTransform(Scale: new Vector3(0.75f)), "Scale", token);
            await CheckAsync(first, observer, id, new ObjectTransform(position, rotation, scale) { UniformScale = true }, "CombinedRestore", token);
            if (original.Material is not { } material)
            {
                throw new LiveCheckException("ObjectMaterialUnavailable");
            }

            await first.Objects.SetMaterialAsync(id, ObjectMaterial.Metal, token);
            await ObserveStateAsync(observer, id, "Material", state => state.Material == ObjectMaterial.Metal, token);
            await first.Objects.SetMaterialAsync(id, material, token);
            await ObserveStateAsync(observer, id, "MaterialRestore", state => state.Material == material, token);
            if (original.Kind is not { } originalKind)
            {
                throw new LiveCheckException("PrimitiveShapeUnavailable");
            }

            foreach (var kind in new[] { PrimitiveKind.Cylinder, PrimitiveKind.Sphere, PrimitiveKind.Torus, originalKind })
            {
                await first.Objects.SetPrimitiveKindAsync(id, kind, token);
                await ObserveStateAsync(observer, id, $"{kind}Shape", state => state.Kind == kind, token);
            }

            var phantom = (original.Flags & ObjectFlags.Phantom) != 0;
            await first.Objects.SetBehaviorAsync(id, new ObjectBehavior(Phantom: phantom == false), token);
            await ObserveStateAsync(observer, id, "Phantom", state => ((state.Flags & ObjectFlags.Phantom) != 0) != phantom, token);
            await first.Objects.SetBehaviorAsync(id, new ObjectBehavior(Phantom: phantom), token);
            await ObserveStateAsync(observer, id, "PhantomRestore", state => ((state.Flags & ObjectFlags.Phantom) != 0) == phantom, token);
            foreach (var field in new[] { ObjectPermissionField.NextOwner, ObjectPermissionField.Group, ObjectPermissionField.Everyone })
            {
                await CheckPermissionsAsync(first, observer, id, field, token);
            }
        }

        private static async Task CheckAsync(SecondLifeClient first, SecondLifeClient observer, Guid id, ObjectTransform transform, string operation, CancellationToken token)
        {
            WorldObjectSnapshot confirmed;
            try
            {
                confirmed = await first.Objects.SetTransformAsync(id, transform, token);
            }
            catch (ObjectException error) when (error.Code == "ObjectTransformReadbackTimeout")
            {
                var state = await first.Objects.GetStateAsync(id, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-editing-readback-mismatch",
                    operation,
                    objectId = id,
                    requestedPosition = transform.Position?.ToString(),
                    observedPosition = state.Position?.ToString(),
                    requestedRotation = transform.Rotation?.ToString(),
                    observedRotation = state.Rotation?.ToString(),
                    requestedScale = transform.Scale?.ToString(),
                    observedScale = state.Scale?.ToString(),
                }));
                throw;
            }
            bool Matches(WorldObjectSnapshot state)
            {
                var positionMatches = transform.Position is null || (state.Position is { } position && confirmed.Position is { } expectedPosition
                    && Vector3.DistanceSquared(position, expectedPosition) <= 0.0004f);
                var rotationMatches = transform.Rotation is null || (state.Rotation is { } rotation && confirmed.Rotation is { } expectedRotation
                    && MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Normalize(expectedRotation))) >= 0.999999f);
                var scaleMatches = transform.Scale is null || (state.Scale is { } scale && confirmed.Scale is { } expectedScale
                    && Vector3.DistanceSquared(scale, expectedScale) <= 0.000001f);
                return positionMatches == true && rotationMatches == true && scaleMatches == true;
            }

            await ObserveStateAsync(observer, id, operation, Matches, token);
        }

        private static async Task CheckPermissionsAsync(SecondLifeClient first, SecondLifeClient observer, Guid id, ObjectPermissionField field, CancellationToken token)
        {
            var initial = PermissionMask(await first.Objects.GetPropertiesAsync(id, token), field);
            var copy = (initial & (uint)ObjectPermissionBits.Copy) != 0;
            var expected = initial ^ (uint)ObjectPermissionBits.Copy;
            var changed = await first.Objects.SetPermissionsAsync(id, new ObjectPermissionChange(field, ObjectPermissionBits.Copy, copy == false), token);
            if (PermissionMask(changed, field) != expected)
            {
                throw new LiveCheckException($"{field}PermissionMismatch");
            }

            await ObservePermissionsAsync(observer, id, field, expected, $"{field}Copy", token);
            var restored = await first.Objects.SetPermissionsAsync(id, new ObjectPermissionChange(field, ObjectPermissionBits.Copy, copy), token);
            if (PermissionMask(restored, field) != initial)
            {
                throw new LiveCheckException($"{field}PermissionRestoreMismatch");
            }

            await ObservePermissionsAsync(observer, id, field, initial, $"{field}CopyRestore", token);
        }

        private static uint PermissionMask(ObjectProperties properties, ObjectPermissionField field)
        {
            return field switch
            {
                ObjectPermissionField.Group => properties.GroupMask,
                ObjectPermissionField.Everyone => properties.EveryoneMask,
                ObjectPermissionField.NextOwner => properties.NextOwnerMask,
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
        }

        private static async Task ObservePermissionsAsync(SecondLifeClient observer, Guid id, ObjectPermissionField field, uint expectedMask, string operation, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var properties = await observer.Objects.GetPropertiesAsync(id, linked.Token);
                    if (PermissionMask(properties, field) == expectedMask)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-editing-check", code = $"{operation}ReadbackConfirmedByBothBots", objectId = id }));
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), linked.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException($"Observer{operation}ReadbackTimeout");
            }
            catch (ObjectException error) when (error.Code == "ObjectPropertiesTimeout")
            {
                throw new LiveCheckException($"Observer{operation}ReadbackTimeout");
            }
        }

        private static async Task ObserveStateAsync(SecondLifeClient observer, Guid id, string operation, Func<WorldObjectSnapshot, bool> matches, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    var state = await observer.Objects.GetStateAsync(id, linked.Token);
                    if (matches(state) == true)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-editing-check", code = $"{operation}ReadbackConfirmedByBothBots", objectId = id }));
                        return;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), linked.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException($"Observer{operation}ReadbackTimeout");
            }
            catch (ObjectException error) when (error.Code == "ObjectStateTimeout")
            {
                throw new LiveCheckException($"Observer{operation}ReadbackTimeout");
            }
        }
    }
}

using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectCreateRayChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid targetId, CancellationToken token)
        {
            var target = await owner.Objects.GetStateAsync(targetId, token);
            if (target.Position is not { } targetPosition)
            {
                throw new LiveCheckException("ObjectCreateRayTargetPositionUnavailable");
            }

            var rayStart = targetPosition + new Vector3(0, 0, 3);
            var created = await owner.Objects.CreateAsync(new ObjectCreation(targetPosition)
            {
                Placement = ObjectPlacement.Raycast,
                RayStart = rayStart,
                RayTargetId = targetId,
            }, token);
            Guid? createdId = created.Id;
            try
            {
                if (created.Position is not { } position
                    || Vector3.DistanceSquared(position, targetPosition) > 4
                    || position.Z < targetPosition.Z - 1)
                {
                    throw new LiveCheckException("ObjectCreateRayTargetNotHonoured");
                }

                var observed = await observer.Objects.GetStateAsync(created.Id, token);
                if (observed.Position is not { } observedPosition
                    || Vector3.DistanceSquared(observedPosition, position) > 0.25f)
                {
                    throw new LiveCheckException("ObjectCreateRayObserverPositionMismatch");
                }

                var batchOffset = new Vector3(1.5f, 0, 0);
                var moved = await owner.Objects.SetTransformsAsync(new[]
                {
                    new ObjectBatchTransform(targetId, new ObjectTransform(Position: targetPosition + batchOffset)),
                    new ObjectBatchTransform(created.Id, new ObjectTransform(Position: position + batchOffset)),
                }, token);
                if (moved.Count != 2
                    || moved[0].Position is not { } movedTarget
                    || moved[1].Position is not { } movedCopy
                    || Vector3.DistanceSquared(movedTarget, targetPosition + batchOffset) > 0.25f
                    || Vector3.DistanceSquared(movedCopy, position + batchOffset) > 0.25f)
                {
                    throw new LiveCheckException("ObjectBatchTransformMismatch");
                }

                var observerTarget = await observer.Objects.GetStateAsync(targetId, token);
                var observerCopy = await observer.Objects.GetStateAsync(created.Id, token);
                if (observerTarget.Position is not { } observedTarget
                    || observerCopy.Position is not { } observedCopy
                    || Vector3.DistanceSquared(observedTarget, targetPosition + batchOffset) > 0.25f
                    || Vector3.DistanceSquared(observedCopy, position + batchOffset) > 0.25f)
                {
                    throw new LiveCheckException("ObjectBatchTransformObserverMismatch");
                }

                var selection = await owner.Objects.SelectAsync([targetId, created.Id], token);
                if (selection.Count != 2 || owner.Objects.SelectedIds.Count != 2
                    || selection.Any(properties => properties.Name.Length == 0))
                {
                    throw new LiveCheckException("ObjectSelectionPropertiesMismatch");
                }

                await owner.Objects.DeselectAsync(cancellationToken: token);
                if (owner.Objects.SelectedIds.Count != 0)
                {
                    throw new LiveCheckException("ObjectSelectionDeselectMismatch");
                }

                await owner.Objects.StartSpinAsync(created.Id, token);
                var spun = await owner.Objects.SpinByAsync(created.Id, MathF.PI / 2, 0, Vector3.UnitX, token);
                var observedRotation = 0f;
                using (var spinDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var spinStop = CancellationTokenSource.CreateLinkedTokenSource(token, spinDeadline.Token))
                {
                    while (true)
                    {
                        var state = await observer.Objects.GetStateAsync(created.Id, spinStop.Token);
                        if (state.Rotation is { } rotation)
                        {
                            observedRotation = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Normalize(spun)));
                            if (observedRotation > 0.999f)
                            {
                                break;
                            }
                        }

                        await Task.Delay(250, spinStop.Token);
                    }
                }

                // The viewer composes the deltas about world axes after the current rotation (LL order is the
                // reverse of System.Numerics), so pitch after yaw is Concatenate(yaw, pitch). Compute that here
                // independently of the library and require both the sent rotation and the observer to match it.
                var expectedSecond = Quaternion.Normalize(Quaternion.Concatenate(
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2)));
                var spunSecond = await owner.Objects.SpinByAsync(created.Id, 0, MathF.PI / 2, Vector3.UnitX, token);
                var compositionDot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(spunSecond), expectedSecond));
                if (compositionDot < 0.999f)
                {
                    throw new LiveCheckException("ObjectSpinCompositionOrderMismatch");
                }

                var observedSecond = 0f;
                using (var spinDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var spinStop = CancellationTokenSource.CreateLinkedTokenSource(token, spinDeadline.Token))
                {
                    while (true)
                    {
                        var state = await observer.Objects.GetStateAsync(created.Id, spinStop.Token);
                        if (state.Rotation is { } rotation)
                        {
                            observedSecond = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), expectedSecond));
                            if (observedSecond > 0.999f)
                            {
                                break;
                            }
                        }

                        await Task.Delay(250, spinStop.Token);
                    }
                }
                await owner.Objects.StopSpinAsync(created.Id, token);

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-create-ray",
                    code = "RayTargetCreationBatchTransformAndSelectionConfirmed",
                    targetId,
                    createdId = created.Id,
                    targetPosition = targetPosition.ToString(),
                    createdPosition = position.ToString(),
                    observerPosition = observedPosition.ToString(),
                    targetMovedTo = observedTarget.ToString(),
                    copyMovedTo = observedCopy.ToString(),
                    selectedNames = selection.Select(properties => properties.Name).ToArray(),
                    spunRotation = spun.ToString(),
                    spinRotationDot = observedRotation,
                    spinCompositionDot = compositionDot,
                    observedSpinCompositionDot = observedSecond,
                }));
                await owner.Objects.DeleteAsync(created.Id, token);
                createdId = null;
            }
            finally
            {
                if (createdId is { } cleanupId)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    try
                    {
                        await owner.Objects.DeleteAsync(cleanupId, cleanup.Token);
                    }
                    catch (ObjectException)
                    {
                    }
                }
            }
        }
    }
}

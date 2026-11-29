using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectLinkingChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient observer, Guid rootId, CancellationToken token)
        {
            var root = await first.Objects.GetStateAsync(rootId, token);
            if (root.Position is not { } position)
            {
                throw new LiveCheckException("LinkRootPositionUnavailable");
            }

            Guid? childId = null;
            try
            {
                var near = position + Vector3.UnitX;
                var child = await first.Objects.CreateAsync(new ObjectCreation(near - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = near + new Vector3(0, 0, 2),
                }, token);
                childId = child.Id;
                if (child.Position is not { } childWorld)
                {
                    throw new LiveCheckException("LinkChildPositionUnavailable");
                }

                await ObserveHierarchyAsync(observer, rootId, child.Id, linked: false, childWorld, token);
                var properties = await observer.Objects.GetPropertiesAsync(child.Id, token);
                if (properties.OwnerId != first.Avatar.Id || properties.CreatorId != first.Avatar.Id)
                {
                    throw new LiveCheckException("ObserverLinkChildOwnershipMismatch");
                }

                await first.Objects.LinkAsync(rootId, [child.Id], token);
                await ObserveHierarchyAsync(observer, rootId, child.Id, linked: true, childWorld, token);
                Write("LinkParentAndWorldPositionConfirmedByBothBots", child.Id);
                var linkedRoot = await first.Objects.GetStateAsync(rootId, token);
                if (linkedRoot.Position is not { } linkedPosition)
                {
                    throw new LiveCheckException("LinkedRootPositionUnavailable");
                }

                await first.Objects.SetTransformAsync(rootId, new ObjectTransform(Position: linkedPosition + Vector3.UnitY), token);
                var expectedWorld = childWorld + Vector3.UnitY;
                await ObserveHierarchyAsync(first, rootId, child.Id, linked: true, expectedWorld, token);
                await ObserveHierarchyAsync(observer, rootId, child.Id, linked: true, expectedWorld, token);
                Write("LinkedChildMovementConfirmedByBothBots", child.Id);
                var movedRoot = await first.Objects.GetStateAsync(rootId, token);
                var linkedChild = await first.Objects.GetStateAsync(child.Id, token);
                if (movedRoot.Position is not { } movedPosition
                    || linkedChild.ParentLocalId != movedRoot.LocalId || linkedChild.Position is not { } partPosition || linkedChild.Scale is not { } partScale)
                {
                    throw new LiveCheckException("LinkedPartTransformUnavailable");
                }

                var movedRotation = movedRoot.Rotation ?? Quaternion.Identity;
                var requestedPart = partPosition + new Vector3(0.25f, 0, 0.25f);
                var requestedScale = partScale + new Vector3(0.05f);
                var partEdit = await first.Objects.SetPartTransformAsync(child.Id, new ObjectPartTransform(Position: requestedPart, Scale: requestedScale), token);
                if (partEdit.ParentLocalId != movedRoot.LocalId || partEdit.Position is not { } partReadback || Vector3.DistanceSquared(partReadback, requestedPart) > 0.0004f)
                {
                    throw new LiveCheckException("LinkedPartTransformReadbackMismatch");
                }

                var partWorld = movedPosition + Vector3.Transform(requestedPart, movedRotation);
                await ObserveHierarchyAsync(first, rootId, child.Id, linked: true, partWorld, token);
                await ObserveHierarchyAsync(observer, rootId, child.Id, linked: true, partWorld, token);
                var observerPart = await observer.Objects.GetStateAsync(child.Id, token);
                if (observerPart.ParentLocalId != movedRoot.LocalId || observerPart.Position is not { } observerPartPosition
                    || Vector3.DistanceSquared(observerPartPosition, requestedPart) > 0.0004f)
                {
                    throw new LiveCheckException("ObserverLinkedPartTransformMismatch");
                }

                Write("LinkedPartTransformConfirmedByBothBots", child.Id);
                var rootBeforeMaterial = await first.Objects.GetStateAsync(rootId, token);
                var childMaterial = await first.Objects.SetMaterialAsync(child.Id, ObjectMaterial.Metal, token);
                if (childMaterial.Material != ObjectMaterial.Metal)
                {
                    throw new LiveCheckException("LinkedChildMaterialReadbackMismatch");
                }

                var observerChildMaterial = await observer.Objects.GetStateAsync(child.Id, token);
                var observerRootMaterial = await observer.Objects.GetStateAsync(rootId, token);
                if (observerChildMaterial.Material != ObjectMaterial.Metal
                    || observerRootMaterial.Material != rootBeforeMaterial.Material)
                {
                    throw new LiveCheckException("LinkedChildMaterialObserverMismatch");
                }

                Write("LinkedChildMaterialConfirmedByBothBots", child.Id);
                var noneShape = await first.Objects.SetPhysicsAsync(child.Id, new ObjectPhysicsChange(ShapeType: ObjectPhysicsShapeType.None), token);
                if (noneShape.ShapeType != ObjectPhysicsShapeType.None)
                {
                    throw new LiveCheckException("LinkedChildNonePhysicsNotConfirmed");
                }

                await first.Objects.UnlinkAsync([child.Id], token);
                var converted = await first.Objects.GetPhysicsAsync(child.Id, token);
                if (converted.ShapeType != ObjectPhysicsShapeType.ConvexHull)
                {
                    throw new LiveCheckException("LinkedChildNonePhysicsNotConvertedOnDelink");
                }

                Write("LinkedChildNonePhysicsConvertedToConvexHullOnDelink", child.Id);
                await ObserveHierarchyAsync(observer, rootId, child.Id, linked: false, partWorld, token);
                Write("UnlinkParentAndWorldPositionConfirmedByBothBots", child.Id);
                await first.Objects.DeleteAsync(child.Id, token);
                await ObserveRemovalAsync(observer, child.Id, token);
                Write("ChildRemovalConfirmedByBothBots", child.Id);
                childId = null;
            }
            finally
            {
                if (childId is { } id && first.Objects.GetObserved().Any(item => item.Id == id) == true)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var properties = await first.Objects.GetPropertiesAsync(id, cleanup.Token);
                    if (properties.OwnerId != first.Avatar.Id || properties.CreatorId != first.Avatar.Id)
                    {
                        throw new LiveCheckException("LinkCleanupOwnershipMismatch");
                    }

                    var child = await first.Objects.GetStateAsync(id, cleanup.Token);
                    if (child.ParentLocalId != 0)
                    {
                        await first.Objects.UnlinkAsync([id], cleanup.Token);
                    }

                    await first.Objects.DeleteAsync(id, cleanup.Token);
                    Write("ChildCleanupRemovalConfirmed", id);
                }
            }
        }

        private static async Task ObserveHierarchyAsync(SecondLifeClient client, Guid rootId, Guid childId, bool linked, Vector3 expectedWorld, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (true)
                {
                    if (client.Objects.GetObserved().Any(item => item.Id == childId) == true)
                    {
                        var root = await client.Objects.GetStateAsync(rootId, bounded.Token);
                        var child = await client.Objects.GetStateAsync(childId, bounded.Token);
                        var expectedParent = linked == true ? root.LocalId : 0;
                        if (root.ParentLocalId == 0 && child.ParentLocalId == expectedParent && child.Position is { } childPosition)
                        {
                            var world = childPosition;
                            if (linked == true)
                            {
                                if (root.Position is not { } rootPosition || root.Rotation is not { } rootRotation)
                                {
                                    throw new LiveCheckException("LinkRootTransformUnavailable");
                                }

                                world = rootPosition + Vector3.Transform(childPosition, rootRotation);
                            }
                            if (Vector3.DistanceSquared(world, expectedWorld) <= 0.0004f)
                            {
                                return;
                            }
                        }
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), bounded.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("LinkHierarchyObservationTimeout");
            }
        }

        private static async Task ObserveRemovalAsync(SecondLifeClient observer, Guid id, CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                while (observer.Objects.GetObserved().Any(item => item.Id == id) == true)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), bounded.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ObserverLinkChildRemovalTimeout");
            }
        }

        private static void Write(string code, Guid id)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-linking-check", code, objectId = id }));
        }
    }
}

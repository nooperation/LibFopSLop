using System.Numerics;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

/// <summary>Scene/LOD parity items S1, S2, S4, S10, S16, S17, G1, G2, G17, G19, G21, G22, G24 and G25.</summary>
public sealed class WorldSceneParityTests
{
    private static WorldSceneObject Prim(Guid id, uint localId, uint parentLocalId, Vector3 position) =>
        new(id, localId, parentLocalId, position, Quaternion.Identity, Vector3.One, WorldPrimitiveShape.Box, Vector4.One);

    private static int TotalIndices(WorldMesh mesh) =>
        mesh.Indices.Length + mesh.StaticCells.Sum(cell => cell.IndexCount);

    [Fact]
    public void OrphansAreHiddenFromBuildsUntilTheirParentArrives()
    {
        var scene = new WorldScene();
        var childId = Guid.NewGuid();
        scene.AddOrUpdate(Prim(childId, 21, 20, new Vector3(1, 0, 0)) with
        {
            Light = new WorldLocalLight(Vector3.One, 5, 0, 1),
        });

        var orphanSnapshot = scene.Capture();
        Assert.True(WorldSnapshotIndex.IsOrphan(
            orphanSnapshot.Objects.Single(),
            WorldSnapshotIndex.ObjectsByLocalId(orphanSnapshot)));
        // An empty scene still builds the default ground; the orphan must add nothing to it.
        var empty = new WorldScene().Capture();
        var baseline = TotalIndices(WorldMeshBuilder.Build(empty, new Vector3(100, 100, 5), 1000));
        var cellBaseline = TotalIndices(WorldMeshBuilder.Build(empty, new Vector3(100, 100, 5), 1000, staticCellCache: new WorldStaticCellCache()));
        var flat = WorldMeshBuilder.Build(orphanSnapshot, new Vector3(100, 100, 5), 1000);
        Assert.Equal(baseline, TotalIndices(flat));
        Assert.Empty(flat.Lights);
        var cells = WorldMeshBuilder.Build(orphanSnapshot, new Vector3(100, 100, 5), 1000, staticCellCache: new WorldStaticCellCache());
        Assert.Equal(cellBaseline, TotalIndices(cells));
        Assert.Empty(cells.Lights);

        scene.AddOrUpdate(Prim(Guid.NewGuid(), 20, 0, new Vector3(100, 100, 0)));
        var resolved = scene.Capture();
        Assert.False(WorldSnapshotIndex.IsOrphan(
            resolved.Objects.Single(item => item.Id == childId),
            WorldSnapshotIndex.ObjectsByLocalId(resolved)));
        var built = WorldMeshBuilder.Build(resolved, new Vector3(100, 100, 5), 1000);
        Assert.Single(built.Lights);
        // The empty scene's default ground is replaced once objects exist, so compare with the parent alone.
        var parentOnly = new WorldScene();
        parentOnly.AddOrUpdate(Prim(Guid.NewGuid(), 20, 0, new Vector3(100, 100, 0)));
        Assert.True(TotalIndices(built) > TotalIndices(WorldMeshBuilder.Build(parentOnly.Capture(), new Vector3(100, 100, 5), 1000)));
    }

    [Fact]
    public void OrphanDetectionCoversMissingAncestorsAndCycles()
    {
        var child = Prim(Guid.NewGuid(), 3, 2, Vector3.Zero);
        var middle = Prim(Guid.NewGuid(), 2, 1, Vector3.Zero);
        var byLocalId = new Dictionary<uint, WorldSceneObject> { [3] = child, [2] = middle };
        // The grandparent 1 is missing: both the middle prim and its child are orphans.
        Assert.True(WorldSnapshotIndex.IsOrphan(child, byLocalId));
        Assert.True(WorldSnapshotIndex.IsOrphan(middle, byLocalId));

        byLocalId[1] = Prim(Guid.NewGuid(), 1, 0, Vector3.Zero);
        Assert.False(WorldSnapshotIndex.IsOrphan(child, byLocalId));

        var cycleA = Prim(Guid.NewGuid(), 5, 6, Vector3.Zero);
        var cycleB = Prim(Guid.NewGuid(), 6, 5, Vector3.Zero);
        var cyclic = new Dictionary<uint, WorldSceneObject> { [5] = cycleA, [6] = cycleB };
        Assert.True(WorldSnapshotIndex.IsOrphan(cycleA, cyclic));
    }

    [Fact]
    public void RemovingAParentKeepsTheChildIndexSoAReturningParentFindsItsChildren()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var avatar = Prim(avatarId, 10, 0, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(Prim(attachmentId, 11, 10, new Vector3(0, 0, 1)) with { AttachmentPoint = 2 });

        scene.Remove(avatarId);
        scene.AddOrUpdate(avatar);

        var forest = new List<WorldSceneObject>();
        scene.CaptureAvatarForest(forest);
        Assert.Contains(forest, item => item.Id == attachmentId);
    }

    [Fact]
    public void ALocalIdChangeDoesNotStealTheChildrenListOfTheNewId()
    {
        var scene = new WorldScene();
        var avatarId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();
        var avatar = Prim(avatarId, 10, 0, Vector3.Zero) with { Shape = WorldPrimitiveShape.Avatar };
        scene.AddOrUpdate(avatar);
        scene.AddOrUpdate(Prim(Guid.NewGuid(), 11, 10, new Vector3(0, 0, 1)) with { AttachmentPoint = 3 });
        // The attachment already names the avatar's new id (a crossing) before the avatar's own update.
        scene.AddOrUpdate(Prim(attachmentId, 31, 30, new Vector3(0, 0, 1)) with { AttachmentPoint = 2 });
        scene.AddOrUpdate(avatar with { LocalId = 30 });

        var forest = new List<WorldSceneObject>();
        scene.CaptureAvatarForest(forest);
        Assert.Contains(forest, item => item.Id == attachmentId);
    }

    [Fact]
    public void QuantisationNoiseAngularVelocityDoesNotSpin()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        // A zero omega decodes to about -0.001 rad/s per axis: 3e-6 squared, below the 1e-5 gate.
        scene.AddOrUpdate(Prim(id, 1, 0, new Vector3(10, 10, 10)) with
        {
            IsMoving = true,
            AngularVelocity = new Vector3(-0.001f, -0.001f, -0.001f),
            MotionTimestamp = 1,
        });

        Assert.Equal(0, scene.AdvanceMovingObjectMotion(0.05f, nowTimestamp: 1));
        Assert.True(scene.TryGetObject(id, out var after));
        Assert.Equal(Quaternion.Identity, after!.Rotation);
    }

    [Fact]
    public void TargetOmegaSpinSurvivesUpdatesThatRepeatTheSimulatorRotation()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var server = Prim(id, 1, 0, new Vector3(10, 10, 10)) with
        {
            IsMoving = true,
            AngularVelocity = new Vector3(0, 0, 1),
            MotionTimestamp = 1,
        };
        scene.AddOrUpdate(server);
        for (var frame = 0; frame < 5; frame++)
        {
            scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: 1);
        }

        Assert.True(scene.TryGetObject(id, out var spun));
        var spunRotation = spun!.Rotation;
        Assert.NotEqual(Quaternion.Identity, spunRotation);

        // An unrelated update (hover text) carries the unchanged simulator rotation: keep the spin.
        scene.AddOrUpdate(server with { HoverText = "hello" });
        Assert.True(scene.TryGetObject(id, out var kept));
        Assert.True(Quaternion.Dot(spunRotation, kept!.Rotation) > 0.99999f);

        // Re-adding the presented pose (diagnostics, local edits) leaves the spin state untouched.
        scene.AddOrUpdate(kept with { HoverText = "again" });
        Assert.True(scene.TryGetObject(id, out var readded));
        Assert.Equal(kept.Rotation, readded!.Rotation);

        // A new simulator rotation resets the accumulated spin (LLViewerObject::resetRot).
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        scene.AddOrUpdate(server with { Rotation = turned });
        Assert.True(scene.TryGetObject(id, out var reset));
        Assert.Equal(turned, reset!.Rotation);
    }

    [Fact]
    public void PhysicalObjectsResetTheSpinWhenOmegaChanges()
    {
        var scene = new WorldScene();
        var id = Guid.NewGuid();
        var server = Prim(id, 1, 0, new Vector3(10, 10, 10)) with
        {
            IsMoving = true,
            AngularVelocity = new Vector3(0, 0, 1),
            MotionTimestamp = 1,
            Flags = ObjectFlags.Physics,
        };
        scene.AddOrUpdate(server);
        scene.AdvanceMovingObjectMotion(0.1f, nowTimestamp: 1);

        scene.AddOrUpdate(server with { AngularVelocity = new Vector3(0, 0, 2) });
        Assert.True(scene.TryGetObject(id, out var reset));
        Assert.Equal(Quaternion.Identity, reset!.Rotation);
    }

    [Fact]
    public void DynamicBasisIsNotReusedWhileAMovingRootCarriesAFlexiblePrim()
    {
        static WorldScene CreateScene(bool flexibleChild)
        {
            var scene = new WorldScene();
            scene.AddOrUpdate(Prim(Guid.NewGuid(), 1, 0, new Vector3(10, 10, 10)) with
            {
                IsMoving = true,
                Velocity = new Vector3(1, 0, 0),
                MotionTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            var child = Prim(Guid.NewGuid(), 2, 1, new Vector3(0, 0, 1));
            scene.AddOrUpdate(flexibleChild
                ? child with { Parameters = new WorldPrimitiveParameters { PathCurve = 0x80 } }
                : child);
            return scene;
        }

        var rigid = CreateScene(flexibleChild: false);
        rigid.CaptureDynamicBuild();
        Assert.True(rigid.AdvanceMovingObjectMotion(0.016f) > 0);
        rigid.CaptureDynamicBuild();
        Assert.Equal(1, rigid.DynamicBasisReuses);

        var flexible = CreateScene(flexibleChild: true);
        flexible.CaptureDynamicBuild();
        Assert.True(flexible.AdvanceMovingObjectMotion(0.016f) > 0);
        flexible.CaptureDynamicBuild();
        Assert.Equal(0, flexible.DynamicBasisReuses);
    }

    [Fact]
    public void LinkedChildLodUsesItsWorldPositionNotTheParentRelativeOne()
    {
        // A cylinder child 1 m from its root, both near (200, 200): built as a child it must get the
        // same detail as the identical prim placed as a root at the resolved position.
        var cylinder = new WorldPrimitiveParameters { ProfileCurve = 0x00 };
        var linked = new WorldScene();
        linked.AddOrUpdate(Prim(Guid.NewGuid(), 1, 0, new Vector3(200, 200, 0)) with { Scale = new Vector3(0.01f) });
        linked.AddOrUpdate(Prim(Guid.NewGuid(), 2, 1, new Vector3(1, 0, 0)) with { Parameters = cylinder });
        var unlinked = new WorldScene();
        unlinked.AddOrUpdate(Prim(Guid.NewGuid(), 1, 0, new Vector3(200, 200, 0)) with { Scale = new Vector3(0.01f) });
        unlinked.AddOrUpdate(Prim(Guid.NewGuid(), 2, 0, new Vector3(201, 200, 0)) with { Parameters = cylinder });

        var camera = new Vector3(201, 200, 2);
        Assert.Equal(
            TotalIndices(WorldMeshBuilder.Build(unlinked.Capture(), camera, 1000)),
            TotalIndices(WorldMeshBuilder.Build(linked.Capture(), camera, 1000)));
        Assert.Equal(
            TotalIndices(WorldMeshBuilder.Build(unlinked.Capture(), camera, 1000, staticCellCache: new WorldStaticCellCache())),
            TotalIndices(WorldMeshBuilder.Build(linked.Capture(), camera, 1000, staticCellCache: new WorldStaticCellCache())));

        var child = linked.Capture().Objects.Single(item => item.LocalId == 2);
        Assert.Equal(3, WorldMeshBuilder.SelectVolumeLod(child, camera, new Vector3(201, 200, 0), 1f));
        Assert.Equal(0, WorldMeshBuilder.SelectVolumeLod(child, camera, 1f));
    }

    [Fact]
    public void LodRadiusUsesTheOfficialScaleBias()
    {
        var scale = new Vector3(2, 4, 8);
        var box = Prim(Guid.NewGuid(), 1, 0, Vector3.Zero) with { Scale = scale, Parameters = new WorldPrimitiveParameters { ProfileCurve = 0x01 } };
        var cylinder = box with { Parameters = new WorldPrimitiveParameters { ProfileCurve = 0x00 } };
        var torus = box with { Parameters = new WorldPrimitiveParameters { PathCurve = 0x20, ProfileCurve = 0x00 } };
        var mesh = cylinder with { GeometryAssetId = Guid.NewGuid(), SculptType = 5 };

        Assert.Equal((scale * 0.5f).Length(), WorldMeshBuilder.VolumeLodRadius(box), 5);
        Assert.Equal((scale * new Vector3(0.6f, 0.6f, 0)).Length(), WorldMeshBuilder.VolumeLodRadius(cylinder), 5);
        Assert.Equal((scale * 0.6f).Length(), WorldMeshBuilder.VolumeLodRadius(torus), 5);
        Assert.Equal((scale * 0.5f).Length(), WorldMeshBuilder.VolumeLodRadius(mesh), 5);
    }

    [Fact]
    public void LodFormulaFollowsCalcLodIncludingTheFactorTerms()
    {
        // Radius 1, factor 1: d=20 -> 20 * 0.9 * PI/3 = 18.85, tan round(1 / 18.85) = 0.05 -> LOD 1.
        Assert.Equal(0.05f, WorldMeshBuilder.VolumeLodTangent(20f, 1f, 1f), 4);
        Assert.Equal(1, WorldMeshBuilder.ComputeVolumeLod(20f, 1f, 1f));
        // Factor 2 doubles the tangent and shortens the distance by 1 - 0.2: 2 / (20 * 0.8 * PI/3)
        // = 0.119 -> 0.12 -> LOD 2.
        Assert.Equal(0.12f, WorldMeshBuilder.VolumeLodTangent(20f, 1f, 2f), 4);
        Assert.Equal(2, WorldMeshBuilder.ComputeVolumeLod(20f, 1f, 2f));
        // Inside 2 * factor the distance ramps as d^2 / (2 factor): 1 m -> 0.9^2/2 * PI/3 = 0.42.
        Assert.Equal(2.38f, WorldMeshBuilder.VolumeLodTangent(1f, 1f, 1f), 4);
        // Threshold edges: tan <= 0.03 -> 0, <= 0.06 -> 1, <= 0.24 -> 2, else 3.
        Assert.Equal(0, WorldMeshBuilder.VolumeLodFromTangent(0.03f));
        Assert.Equal(1, WorldMeshBuilder.VolumeLodFromTangent(0.06f));
        Assert.Equal(2, WorldMeshBuilder.VolumeLodFromTangent(0.24f));
        Assert.Equal(3, WorldMeshBuilder.VolumeLodFromTangent(0.25f));
        Assert.Equal(3, WorldMeshBuilder.ComputeVolumeLod(0f, 1f, 1f));
    }

    [Fact]
    public void RenderVolumeLodFactorDefaultsToTheOfficialValueAndDrivesMeshLod()
    {
        // app_settings/settings.xml RenderVolumeLODFactor = 1.0. The static is not mutated here because
        // test classes run in parallel; the explicit-factor overload shows the factor's effect.
        Assert.Equal(1f, WorldMeshBuilder.RenderVolumeLodFactor);
        var box = Prim(Guid.NewGuid(), 1, 0, new Vector3(20, 0, 0));
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(box, Vector3.Zero, box.Position, 1f));
        Assert.Equal(2, WorldMeshBuilder.SelectMeshLod(box, Vector3.Zero, box.Position, 2f));
        Assert.Equal(1, WorldMeshBuilder.SelectMeshLod(box, Vector3.Zero, box.Position, float.NaN));
    }

    [Fact]
    public void AMeshIsNeverShownCoarserThanItsDistanceAsksFor()
    {
        // From whatever level it had before; the band against flicker may only keep it finer.
        var box = Prim(Guid.NewGuid(), 1, 0, Vector3.Zero) with { GeometryAssetId = Guid.NewGuid(), GeometryType = 5 };
        for (var distance = 0.5f; distance < 80f; distance += 0.05f)
        {
            var position = new Vector3(distance, 0f, 0f);
            var wanted = WorldMeshBuilder.SelectMeshLod(box with { GeometryAssetId = Guid.Empty }, Vector3.Zero, position, 1f);
            for (var current = 0; current <= 3; current++)
            {
                var chosen = WorldMeshBuilder.SelectMeshLod(box with { GeometryLod = current }, Vector3.Zero, position, 1f);
                Assert.InRange(chosen, wanted, Math.Max(wanted, current));
                // And it settles: asked again at the level it chose, it stays there
                Assert.Equal(chosen, WorldMeshBuilder.SelectMeshLod(box with { GeometryLod = chosen }, Vector3.Zero, position, 1f));
            }
        }
    }

    [Fact]
    public void DrawDistanceCullUsesTheBoundingSphere()
    {
        // Origin 110 m away with a 64 m wide object: its near half reaches 78 m, inside 100 m.
        Assert.False(WorldMeshBuilder.IsBeyondDrawDistance(Vector3.Zero, new Vector3(110, 0, 0), new Vector3(64, 64, 1), 100f * 100f));
        Assert.True(WorldMeshBuilder.IsBeyondDrawDistance(Vector3.Zero, new Vector3(110, 0, 0), new Vector3(1, 1, 1), 100f * 100f));

        var scene = new WorldScene();
        scene.AddOrUpdate(Prim(Guid.NewGuid(), 1, 0, new Vector3(110, 0, 0)) with { Scale = new Vector3(64, 64, 1) });
        Assert.True(TotalIndices(WorldMeshBuilder.Build(scene.Capture(), Vector3.Zero, 100)) > 0);
    }

    [Fact]
    public void GltfTextureTransformMatchesKhrTextureTransform()
    {
        var transform = new WorldTextureTransform(new Vector2(2, 1), new Vector2(0.1f, 0.2f), MathF.PI / 2);
        // offset + R(-r) * (scale * uv): scaled (1, 0.25) turned by -90 degrees is (0.25, -1).
        var result = transform.ApplyGltf(new Vector2(0.5f, 0.25f));
        Assert.Equal(0.35f, result.X, 4);
        Assert.Equal(-0.8f, result.Y, 4);

        var material = new WorldSurfaceMaterial
        {
            TextureScale = new Vector2(2, 1),
            TextureOffset = new Vector2(0.1f, 0.2f),
            TextureRotation = MathF.PI / 2,
            UsesCenteredTextureTransform = false,
            FlipTextureInputV = false,
        };
        Assert.Equal(result, material.SurfaceToTexture(new Vector2(0.5f, 0.25f)));
    }

    [Fact]
    public void FullyTransparentFacesAreFlaggedForSkipping()
    {
        Assert.True(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), AlphaMode = WorldAlphaMode.Blend }.IsFullyTransparent);
        Assert.False(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), Glow = 0.2f }.IsFullyTransparent);
        Assert.False(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0), AlphaMode = WorldAlphaMode.Mask }.IsFullyTransparent);
        Assert.False(new WorldSurfaceMaterial { Color = new Vector4(1, 1, 1, 0.01f) }.IsFullyTransparent);
    }

    [Fact]
    public void FoliageSpeciesAndTextureEntryFallbackFollowTheOfficialSources()
    {
        // Grass reads the State byte; trees read GenericData[0].
        Assert.Equal(3, WorldFoliageSpecies.SpeciesByte(WorldPrimitiveShape.Grass, 3, [7]));
        Assert.Equal(7, WorldFoliageSpecies.SpeciesByte(WorldPrimitiveShape.Tree, 3, [7]));
        Assert.Equal(0, WorldFoliageSpecies.SpeciesByte(WorldPrimitiveShape.Tree, 3, []));

        var fallback = WorldSurfaceMaterial.TextureEntryDecodeFallback;
        Assert.Equal(Vector4.One, fallback.Color);
        Assert.Equal(WorldSurfaceMaterial.DefaultTextureId, fallback.TextureId);
    }

    [Fact]
    public void SecondLifeMeshFacesKeepAPlywoodTextureEntryTexture()
    {
        // SL mesh assets carry no material definitions, so the TextureEntry (plywood included) is the
        // face material as-is.
        var plywood = new WorldSurfaceMaterial { TextureId = WorldSurfaceMaterial.DefaultTextureId };
        var composed = WorldScene.ComposeMeshMaterials(Array.Empty<WorldSurfaceMaterial>(), [plywood]);
        Assert.Equal(WorldSurfaceMaterial.DefaultTextureId, Assert.Single(composed).TextureId);
    }

    [Fact]
    public void StaticCellRebuildsNeverPublishPooledArrays()
    {
        var scene = new WorldScene();
        var cache = new WorldStaticCellCache();
        for (var index = 0; index < 200; index++)
        {
            scene.AddOrUpdate(Prim(Guid.NewGuid(), (uint)(index + 1), 0, new Vector3(5 + (index % 20), 5 + (index / 20), 0)));
        }

        for (var round = 0; round < 4; round++)
        {
            WorldMeshBuilder.Build(scene.Capture(), new Vector3(10, 10, 5), 1000, staticCellCache: cache);
            cache.ReleaseRetiredAssemblyBuffers(cache.BuildSequence);
            scene.AddOrUpdate(Prim(Guid.NewGuid(), (uint)(1000 + round), 0, new Vector3(6 + round, 6, 0)));
        }

        Assert.Equal(0, cache.AssemblyPoolLifetimeViolations);
    }
}

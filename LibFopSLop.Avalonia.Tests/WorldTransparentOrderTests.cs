using System.Numerics;
using System.Reflection;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldTransparentOrderTests
{
    [Fact]
    public void FaceSortDepthMovesTheFaceCentreAQuarterExtentTowardTheCamera()
    {
        // lldrawable.cpp:905-919: v = c - eye; v[j] -= 0.25 * (ext1 - ext0)[j] * at[j]; dist = v . at.
        var at = Vector3.Normalize(new Vector3(1, 0.5f, -0.25f));
        var center = new Vector3(10, 2, -3);
        var half = new Vector3(2, 1, 0.5f);
        var eye = new Vector3(1, 1, 1);
        var box = half * 2f * 0.25f;
        var v = center - eye;
        v -= box * at;
        var expected = Vector3.Dot(v, at);

        Assert.Equal(expected, WorldTransparentSort.FaceSortDepth(center, half, eye, at), 4);
        // A flat face seen edge-on keeps its centre depth.
        Assert.Equal(9f, WorldTransparentSort.FaceSortDepth(new Vector3(10, 0, 0), new Vector3(0, 3, 3), new Vector3(1, 0, 0), Vector3.UnitX), 4);
    }

    [Fact]
    public void ProjectedSphereBoundsAreTheTangentsFromTheEye()
    {
        var bounds = WorldTransparentSort.ProjectSphere(0f, 0f, 10f, 1f);
        var tangent = 1f / MathF.Sqrt(99f);
        Assert.Equal(-tangent, bounds.MinX, 4);
        Assert.Equal(tangent, bounds.MaxX, 4);
        Assert.Equal(-tangent, bounds.MinY, 4);
        Assert.Equal(tangent, bounds.MaxY, 4);

        // Off-axis spheres: every point of the sphere projects inside the bounds.
        var off = WorldTransparentSort.ProjectSphere(4f, -2f, 6f, 1.5f);
        for (var sample = 0; sample < 200; sample++)
        {
            var angle = sample * 0.7f;
            var direction = Vector3.Normalize(new Vector3(MathF.Cos(angle), MathF.Sin(angle * 1.3f), MathF.Sin(angle)));
            var point = new Vector3(4f, -2f, 6f) + direction * 1.5f;
            Assert.InRange(point.X / point.Z, off.MinX - 1e-4f, off.MaxX + 1e-4f);
            Assert.InRange(point.Y / point.Z, off.MinY - 1e-4f, off.MaxY + 1e-4f);
        }

        // A sphere that reaches the camera plane overlaps everything.
        Assert.Equal(WorldScreenBounds.Unbounded, WorldTransparentSort.ProjectSphere(0f, 0f, 0.5f, 1f));
        Assert.Equal(WorldScreenBounds.Unbounded, WorldTransparentSort.ProjectSphere(0f, 0f, -5f, 1f));
        Assert.True(WorldScreenBounds.Unbounded.Overlaps(bounds));
    }

    [Fact]
    public void InterleavedOverlappingFacesKeepOneRunPerMaterialChange()
    {
        // Six panes, materials A B A B A B far to near, all on the view axis: every pane covers the
        // next, so each must be its own draw in depth order.
        var builder = new WorldTransparentRunBuilder();
        var runs = new List<int>();
        for (var pane = 0; pane < 6; pane++)
        {
            var depth = 10f - pane * 0.3f;
            runs.Add(builder.Add(pane % 2, WorldTransparentSort.ProjectSphere(0f, 0f, depth, 0.8f), depth));
        }

        Assert.Equal(6, builder.RunCount);
        Assert.Equal([0, 1, 2, 3, 4, 5], runs);
        for (var run = 1; run < builder.RunCount; run++)
        {
            Assert.True(builder.GetRun(run).FirstDepth <= builder.GetRun(run - 1).FirstDepth);
        }
    }

    [Fact]
    public void NonOverlappingFacesOfOneMaterialMergeAcrossOtherRuns()
    {
        // Two trees side by side: A cards on the left, B cards on the right, interleaved in depth.
        // Neither covers the other, so each material draws once.
        var builder = new WorldTransparentRunBuilder();
        for (var card = 0; card < 10; card++)
        {
            var depth = 20f - card * 0.5f;
            var lateral = card % 2 == 0 ? -6f : 6f;
            builder.Add(card % 2, WorldTransparentSort.ProjectSphere(lateral, 0f, depth, 0.5f), depth);
        }

        Assert.Equal(2, builder.RunCount);
        Assert.Equal(5, builder.GetRun(0).Count);
        Assert.Equal(5, builder.GetRun(1).Count);
        Assert.Equal(4, builder.PulledForward);
    }

    [Fact]
    public void RunsSplitAtTheDepthSpanAndJoinFreelyPastTheRunCap()
    {
        var builder = new WorldTransparentRunBuilder { MaximumDepthSpan = 4f };
        var bounds = WorldTransparentSort.ProjectSphere(0f, 0f, 10f, 0.1f);
        Assert.Equal(0, builder.Add(7, bounds, 30f));
        Assert.Equal(0, builder.Add(7, bounds, 27f));
        Assert.Equal(1, builder.Add(7, bounds, 25.5f));

        var capped = new WorldTransparentRunBuilder { MaximumRuns = 2 };
        var front = WorldTransparentSort.ProjectSphere(0f, 0f, 5f, 1f);
        capped.Add(0, front, 10f);
        capped.Add(1, front, 9f);
        // Overlapping, but past the cap: joins the key's run instead of opening a third.
        Assert.Equal(0, capped.Add(0, front, 8f));
        Assert.Equal(2, capped.RunCount);
        Assert.Equal(1, capped.CappedJoins);
    }

    [Fact]
    public void OverlapToleranceIgnoresOrderInsideTheDepthSlab()
    {
        // Two overlapping keys alternating every 5 cm: strict order needs a run per item.
        var strict = new WorldTransparentRunBuilder();
        var slab = new WorldTransparentRunBuilder { OverlapTolerance = 0.5f };
        var bounds = WorldTransparentSort.ProjectSphere(0f, 0f, 10f, 1f);
        for (var item = 0; item < 100; item++)
        {
            var depth = 10f - item * 0.05f;
            strict.Add(item % 2, bounds, depth);
            slab.Add(item % 2, bounds, depth);
        }

        Assert.Equal(100, strict.RunCount);
        // A run closes once the other key's run reaches 0.5 m behind the current item.
        Assert.InRange(slab.RunCount, 8, 14);
        for (var run = 1; run < slab.RunCount; run++)
        {
            Assert.True(slab.GetRun(run).FirstDepth <= slab.GetRun(run - 1).FirstDepth);
        }
    }

    [Fact]
    public void WaterPoolsFollowTheOfficialGroupBoundsTest()
    {
        // Eye above the water: below goes first, above after, straddling both.
        Assert.Equal(WorldWaterPool.PreWater, WorldTransparentSort.ClassifyWaterPool(10f, 19f, 20f, 25f));
        Assert.Equal(WorldWaterPool.PostWater, WorldTransparentSort.ClassifyWaterPool(21f, 23f, 20f, 25f));
        Assert.Equal(WorldWaterPool.Both, WorldTransparentSort.ClassifyWaterPool(19f, 21f, 20f, 25f));
        // Eye under the water: the roles flip.
        Assert.Equal(WorldWaterPool.PostWater, WorldTransparentSort.ClassifyWaterPool(10f, 19f, 20f, 15f));
        Assert.Equal(WorldWaterPool.PreWater, WorldTransparentSort.ClassifyWaterPool(21f, 23f, 20f, 15f));
        Assert.Equal(WorldWaterPool.Both, WorldTransparentSort.ClassifyWaterPool(19f, 21f, 20f, 15f));

        // waterSign: the pre pool keeps the far side (below from above), the post pool the near side.
        Assert.Equal(-1f, WorldTransparentSort.WaterClipSign(preWater: true, 20f, 25f));
        Assert.Equal(1f, WorldTransparentSort.WaterClipSign(preWater: false, 20f, 25f));
        Assert.Equal(1f, WorldTransparentSort.WaterClipSign(preWater: true, 20f, 15f));
        Assert.Equal(-1f, WorldTransparentSort.WaterClipSign(preWater: false, 20f, 15f));
    }

    [Fact]
    public void AlphaListOrdersPoolsPhasesThenDepthWithStableTies()
    {
        var entryType = typeof(WorldViewport).GetNestedType("TransparentEntry", BindingFlags.NonPublic)!;
        var listType = typeof(List<>).MakeGenericType(entryType);
        byte Phase(string name) => (byte)typeof(WorldViewport)
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
        object Entry(string phase, float depth, int order, float minY, float maxY, bool water = false)
        {
            var entry = Activator.CreateInstance(entryType)!;
            var batch = new WorldDrawBatch(
                0,
                3,
                new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, IsWater = water },
                Vector3.Zero,
                false,
                Array.Empty<Guid>(),
                Array.Empty<float>(),
                Array.Empty<float>());
            entryType.GetField("Batch")!.SetValue(entry, batch);
            entryType.GetField("Phase")!.SetValue(entry, Phase(phase));
            entryType.GetField("Depth")!.SetValue(entry, depth);
            entryType.GetField("Order")!.SetValue(entry, order);
            entryType.GetField("ParticleBatch")!.SetValue(entry, -1);
            entryType.GetField("MinY")!.SetValue(entry, minY);
            entryType.GetField("MaxY")!.SetValue(entry, maxY);
            return entry;
        }

        var entries = (System.Collections.IList)Activator.CreateInstance(listType)!;
        entries.Add(Entry("TransparentPhaseSorted", 15f, 0, 22f, 23f));
        entries.Add(Entry("TransparentPhaseRigged", 5f, 3, 22f, 24f));
        entries.Add(Entry("TransparentPhaseWater", 50f, 0, 20f, 20f, water: true));
        entries.Add(Entry("TransparentPhaseSorted", 20f, 1, 19f, 21f));
        entries.Add(Entry("TransparentPhaseRigged", 5f, 1, 22f, 24f));
        entries.Add(Entry("TransparentPhaseAvatarJoint", 3f, 0, 22f, 24f));
        entries.Add(Entry("TransparentPhaseSorted", 30f, 2, 10f, 12f));

        var pre = (System.Collections.IList)Activator.CreateInstance(listType)!;
        var post = (System.Collections.IList)Activator.CreateInstance(listType)!;
        var split = typeof(WorldViewport).GetMethod("SplitTransparentByWater", BindingFlags.NonPublic | BindingFlags.Static)!;
        var straddling = (int)split.Invoke(null, [entries, pre, post, (float?)20f, 25f])!;
        Assert.Equal(1, straddling);

        var comparer = typeof(WorldViewport).GetField("s_compareTransparentEntries", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        listType.GetMethod("Sort", [comparer.GetType()])!.Invoke(pre, [comparer]);
        listType.GetMethod("Sort", [comparer.GetType()])!.Invoke(post, [comparer]);
        string Describe(object entry) =>
            $"{entryType.GetField("Phase")!.GetValue(entry)}:{entryType.GetField("Depth")!.GetValue(entry)}:{entryType.GetField("Order")!.GetValue(entry)}:{entryType.GetField("WaterClip")!.GetValue(entry)}";

        // Pre-water: hair joint first (avatar pool), then the underwater and straddling groups far to near.
        Assert.Equal(
            [$"{Phase("TransparentPhaseAvatarJoint")}:3:0:False", $"{Phase("TransparentPhaseSorted")}:30:2:False", $"{Phase("TransparentPhaseSorted")}:20:1:True"],
            pre.Cast<object>().Select(Describe).ToArray());
        // Post-water: the surface, the rigged pre-pass in build order (equal avatar depth), then the rest.
        Assert.Equal(
            [
                $"{Phase("TransparentPhaseWater")}:50:0:False",
                $"{Phase("TransparentPhaseRigged")}:5:1:False",
                $"{Phase("TransparentPhaseRigged")}:5:3:False",
                $"{Phase("TransparentPhaseSorted")}:20:1:True",
                $"{Phase("TransparentPhaseSorted")}:15:0:False",
            ],
            post.Cast<object>().Select(Describe).ToArray());
    }

    [Fact]
    public void OnlyWorldSpaceBlendedStaticBatchesAreFaceSorted()
    {
        var blend = new WorldSurfaceMaterial { AlphaMode = WorldAlphaMode.Blend, Color = new Vector4(1, 1, 1, 0.5f) };
        var batch = CreateBatch(blend);
        Assert.True(WorldViewport.IsFaceSortableBlendBatch(batch));
        Assert.False(WorldViewport.IsFaceSortableBlendBatch(CreateBatch(blend with { AlphaMode = WorldAlphaMode.Opaque })));
        Assert.False(WorldViewport.IsFaceSortableBlendBatch(CreateBatch(blend with { IsWater = true })));
        Assert.False(WorldViewport.IsFaceSortableBlendBatch(batch with { ModelObjectId = Guid.NewGuid() }));
        Assert.False(WorldViewport.IsFaceSortableBlendBatch(batch with { SkinRoot = 1 }));
    }

    [Fact]
    public void BlendMinimumAlphaMatchesTheOfficialAlphaPool()
    {
        Assert.Equal(0.004f, WorldViewport.BlendMinimumAlpha);
        Assert.Equal(0.33f, WorldViewport.DepthOfFieldAlphaCutoff);
    }

    [Fact]
    public void HairThreePassThresholdUsesTheAvatarPixelArea()
    {
        // ppm 500 (a 1000 px tall 90-degree view): 5 m is well above 64x64 px, 12 m below it.
        Assert.True(WorldViewport.AvatarPixelArea(5f, 500f) > 64f * 64f);
        Assert.True(WorldViewport.AvatarPixelArea(12f, 500f) < 64f * 64f);
        var range = 8f - 0.225f;
        Assert.Equal((500f / range) * 1.9f * (500f / range) * 0.6f, WorldViewport.AvatarPixelArea(8f, 500f), 2);
        Assert.Equal(float.MaxValue, WorldViewport.AvatarPixelArea(0.1f, 500f));
    }

    [Fact]
    public void ShaderDiscardsBlendBelowMinimumAlphaClipsBothWaterSidesAndSuppressesGlow()
    {
        var method = typeof(WorldViewport).GetMethod("GetShaderSources", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var shaders = Assert.IsAssignableFrom<IReadOnlyList<(string Name, string VertexShader, string FragmentShader)>>(
            method.Invoke(null, [GlProfileType.OpenGLES]));
        var fragment = shaders[0].FragmentShader;
        Assert.Contains("(uAlphaMode == 2 && baseColor.a < uAlphaCutoff)", fragment, StringComparison.Ordinal);
        Assert.Contains("uWaterClip.y > 0.5 && vPosition.y < uWaterClip.x", fragment, StringComparison.Ordinal);
        Assert.Contains("uWaterClip.y < -0.5 && vPosition.y > uWaterClip.x", fragment, StringComparison.Ordinal);
        Assert.Contains("uWaterExclusionMaskPass > 2.5", fragment, StringComparison.Ordinal);
    }

    [Fact]
    public void ParticlesOfDifferentKeysInterleaveByViewDepthWhereTheyOverlap()
    {
        // Region X is render X: the camera at the origin looks along +X at three emitters on the
        // axis, A (far), B, A (near). Overlapping on screen, so the draws must alternate.
        var textureA = Guid.NewGuid();
        var textureB = Guid.NewGuid();
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters(
        [
            CreateEmitter(1, new Vector3(10, 0, 0), textureA),
            CreateEmitter(2, new Vector3(9, 0, 0), textureB),
            CreateEmitter(3, new Vector3(8, 0, 0), textureA),
        ], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batches = simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX);

        Assert.Equal([textureA, textureB, textureA], batches.Select(batch => batch.TextureId).ToArray());
        Assert.Equal(10f, batches[0].SortDepth, 3);
        Assert.Equal(9f, batches[1].SortDepth, 3);
        Assert.Equal(8f, batches[2].SortDepth, 3);
        Assert.All(batches, batch => Assert.True(batch.MinHeight <= 0f && batch.MaxHeight >= 0f));
    }

    [Fact]
    public void SideBySideParticlesOfOneKeyStayOneDraw()
    {
        // A at y=+3 (far and near), B at y=-3 in between: A never covers B, so A draws once.
        var textureA = Guid.NewGuid();
        var textureB = Guid.NewGuid();
        var simulator = new WorldParticleSimulator();
        simulator.SyncEmitters(
        [
            CreateEmitter(1, new Vector3(10, 3, 0), textureA),
            CreateEmitter(2, new Vector3(9.5f, -3, 0), textureB),
            CreateEmitter(3, new Vector3(9, 3, 0), textureA),
        ], generation: 1);
        simulator.Update(0.01f, Vector3.Zero);

        var batches = simulator.CaptureBatches(Vector3.Zero, 1000, -Vector3.UnitX);

        Assert.Equal(2, batches.Count);
        Assert.Equal(textureA, batches[0].TextureId);
        Assert.Equal(12, batches[0].VertexCount);
        Assert.Equal(textureB, batches[1].TextureId);
    }

    private static WorldParticleEmitter CreateEmitter(int id, Vector3 position, Guid texture)
    {
        var system = new WorldParticleSystem
        {
            Crc = (uint)(1000 + id),
            Pattern = 0x01,
            BurstRate = 0.1f,
            BurstPartCount = 1,
            Particle = new WorldParticleData
            {
                MaxAge = 1,
                StartColor = Vector4.One,
                EndColor = Vector4.One,
                StartScale = new Vector2(0.5f, 0.5f),
                EndScale = new Vector2(0.5f, 0.5f),
            },
            TextureId = texture,
        };
        return new WorldParticleEmitter(new Guid(id, 0, 0, new byte[8]), position, Quaternion.Identity, system, Vector3.Zero);
    }

    private static WorldDrawBatch CreateBatch(WorldSurfaceMaterial material)
    {
        return new WorldDrawBatch(0, 6, material, Vector3.Zero, false, Array.Empty<Guid>(), Array.Empty<float>(), Array.Empty<float>());
    }
}

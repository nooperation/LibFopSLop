using LibFopSLop.Avalonia.World;
using Xunit;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldAvatarArenaResidencyTests
{
    private static readonly Guid AvatarA = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid AvatarB = new("bbbbbbbb-0000-0000-0000-000000000002");

    // Two avatars of 100 vertices each plus an empty region-space slice. Opaque batches come first, then the
    // blended ones, as the overlay builder orders them: A uses 30 + 12 indices, B 30 + 18.
    private static WorldAvatarMeshSegment[] Segments(object? keyA, object? keyB, int regionVertices = 0)
    {
        return
        [
            new WorldAvatarMeshSegment(AvatarA, 1, 0, 100, keyA),
            new WorldAvatarMeshSegment(AvatarB, 2, 100, 100, keyB),
            new WorldAvatarMeshSegment(Guid.Empty, 0, 200, regionVertices, null),
        ];
    }

    private static readonly WorldAvatarBatchRange[] Batches =
    [
        new WorldAvatarBatchRange(1, 0, 30),
        new WorldAvatarBatchRange(2, 30, 30),
        new WorldAvatarBatchRange(1, 60, 12),
        new WorldAvatarBatchRange(2, 72, 18),
    ];

    private static WorldAvatarArenaResidency Repacked(object keyA, object keyB, int freeDelayFrames = 2)
    {
        var residency = new WorldAvatarArenaResidency(freeDelayFrames);
        var plan = residency.Plan(Segments(keyA, keyB), Batches, 200, 90);
        Assert.True(plan.Valid);
        Assert.False(residency.TryPlaceIncremental(plan, 0.5));
        residency.CommitRepack(plan, 300, 200);
        return residency;
    }

    [Fact]
    public void RepackKeepsTheMeshOffsetsAndMakesEveryDrawnSegmentResident()
    {
        var residency = new WorldAvatarArenaResidency(2);
        var plan = residency.Plan(Segments(new object(), new object()), Batches, 200, 90);

        Assert.True(plan.Valid);
        Assert.Equal(2, plan.UploadSegments);
        Assert.Equal(0, plan.ReusedSegments);
        // No storage yet: the first upload always repacks.
        Assert.False(residency.TryPlaceIncremental(plan, 1.0));

        residency.CommitRepack(plan, 300, 200);

        Assert.True(plan.Repacked);
        Assert.Equal(new[] { 0, 30, 60, 72 }, plan.BatchGpuStarts);
        Assert.Equal(new long[] { 0, 100, -1 }, plan.VertexStarts);
        Assert.Equal(2, residency.ResidentSegments);
        Assert.Equal(200, residency.VerticesUsed);
        Assert.Equal(90, residency.IndicesUsed);
        Assert.Equal(300, residency.VertexCapacity);
    }

    [Fact]
    public void UnchangedAvatarKeepsItsRangesAndOnlyTheChangedOneIsPlaced()
    {
        var keyA = new object();
        var residency = Repacked(keyA, new object());

        var plan = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);

        Assert.Equal(1, plan.ReusedSegments);
        Assert.Equal(1, plan.UploadSegments);
        Assert.Equal(100, plan.UploadVertices);
        Assert.Equal(48, plan.UploadIndices);
        Assert.Equal(new[] { false, true, false }, plan.Upload);
        Assert.True(residency.TryPlaceIncremental(plan, 0.5));
        // B's replacement goes into free space, not over its still-resident old range.
        Assert.Equal(200, plan.VertexStarts[1]);
        Assert.Equal(90, plan.IndexStarts[1]);

        residency.CommitIncremental(plan);

        // A's batches keep their resident starts; B's are laid out contiguously in its new block.
        Assert.Equal(new[] { 0, 90, 60, 120 }, plan.BatchGpuStarts);
        Assert.Equal(2, residency.ResidentSegments);
        Assert.Equal(1, residency.PendingFrees);
        Assert.Equal(300, residency.VerticesUsed);
        Assert.Equal(138, residency.IndicesUsed);
    }

    [Fact]
    public void RetiredRangesAreFreedOnlyAfterTheFrameDelay()
    {
        var keyA = new object();
        var residency = Repacked(keyA, new object(), freeDelayFrames: 2);
        var plan = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);
        Assert.True(residency.TryPlaceIncremental(plan, 0.5));
        residency.CommitIncremental(plan);

        // The arena is full while B's old range waits: a further change cannot reuse it yet and the
        // placement rolls back cleanly (the caller repacks).
        var tooEarly = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);
        Assert.False(residency.TryPlaceIncremental(tooEarly, 0.5));
        Assert.Equal(300, residency.VerticesUsed);
        Assert.Equal(138, residency.IndicesUsed);

        residency.AdvanceFrame();
        Assert.Equal(1, residency.PendingFrees);
        Assert.Equal(300, residency.VerticesUsed);

        residency.AdvanceFrame();
        Assert.Equal(0, residency.PendingFrees);
        Assert.Equal(200, residency.VerticesUsed);
        Assert.Equal(90, residency.IndicesUsed);

        // Now the next change lands in the space B gave back.
        var later = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);
        Assert.True(residency.TryPlaceIncremental(later, 0.5));
        Assert.Equal(100, later.VertexStarts[1]);
    }

    [Fact]
    public void MostlyChangedOverlayRepacksInsteadOfWritingPerAvatar()
    {
        var keyA = new object();
        var keyB = new object();
        var residency = Repacked(keyA, keyB);

        // Both avatars changed: nothing survives, so one whole upload is cheaper.
        var allChanged = residency.Plan(Segments(new object(), new object()), Batches, 200, 90);
        Assert.False(residency.TryPlaceIncremental(allChanged, 0.5));

        // Half changed with a stricter threshold also repacks; nothing was allocated by the refusal.
        var halfChanged = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);
        Assert.False(residency.TryPlaceIncremental(halfChanged, 0.25));
        Assert.Equal(200, residency.VerticesUsed);
        Assert.Equal(90, residency.IndicesUsed);

        // Nothing changed: every segment is reused and nothing is written.
        var unchanged = residency.Plan(Segments(keyA, keyB), Batches, 200, 90);
        Assert.Equal(0, unchanged.UploadSegments);
        Assert.True(residency.TryPlaceIncremental(unchanged, 0.5));
        residency.CommitIncremental(unchanged);
        Assert.Equal(new[] { 0, 30, 60, 72 }, unchanged.BatchGpuStarts);
        Assert.Equal(0, residency.PendingFrees);
    }

    [Fact]
    public void KeylessOrReshapedSegmentsAreNeverReused()
    {
        var keyA = new object();
        var keyB = new object();
        var residency = new WorldAvatarArenaResidency(2);
        var first = residency.Plan(Segments(keyA, null), Batches, 200, 90);
        residency.CommitRepack(first, 300, 200);

        // B has no content key (rebuilt every time), so it uploads even though A is reused.
        var keyless = residency.Plan(Segments(keyA, null), Batches, 200, 90);
        Assert.Equal(new[] { false, true, false }, keyless.Upload);

        // Same key but a different batch shape: the resident ranges no longer describe the segment.
        var repackedResidency = Repacked(keyA, keyB);
        WorldAvatarBatchRange[] reshaped =
        [
            new WorldAvatarBatchRange(1, 0, 42),
            new WorldAvatarBatchRange(2, 42, 30),
            new WorldAvatarBatchRange(2, 72, 18),
        ];
        var reshapedPlan = repackedResidency.Plan(Segments(keyA, keyB), reshaped, 200, 90);
        Assert.Equal(new[] { true, false, false }, reshapedPlan.Upload);
    }

    [Fact]
    public void UndrawnVerticesAreNotKeptResidentByARepack()
    {
        var residency = new WorldAvatarArenaResidency(2);
        var plan = residency.Plan(Segments(new object(), new object(), regionVertices: 10), Batches, 210, 90);

        Assert.True(plan.Valid);
        Assert.False(plan.Upload[2]);
        residency.CommitRepack(plan, 400, 200);

        Assert.Equal(200, residency.VerticesUsed);
        Assert.Equal(2, residency.ResidentSegments);
    }

    [Fact]
    public void PlansThatDoNotDescribeTheMeshAreInvalid()
    {
        var residency = new WorldAvatarArenaResidency();

        // A vertex gap between segments.
        WorldAvatarMeshSegment[] gap =
        [
            new WorldAvatarMeshSegment(AvatarA, 1, 0, 100, null),
            new WorldAvatarMeshSegment(AvatarB, 2, 110, 90, null),
        ];
        Assert.False(residency.Plan(gap, Batches, 200, 90).Valid);

        // Segments that stop short of the vertex count.
        Assert.False(residency.Plan(Segments(null, null), Batches, 220, 90).Valid);

        // A batch whose root has no segment.
        WorldAvatarBatchRange[] orphan = [new WorldAvatarBatchRange(7, 0, 90)];
        Assert.False(residency.Plan(Segments(null, null), orphan, 200, 90).Valid);

        // A batch drawing from an empty segment.
        WorldAvatarBatchRange[] empty = [new WorldAvatarBatchRange(0, 0, 90)];
        Assert.False(residency.Plan(Segments(null, null), empty, 200, 90).Valid);

        // Batches out of index order.
        WorldAvatarBatchRange[] unordered =
        [
            new WorldAvatarBatchRange(1, 30, 30),
            new WorldAvatarBatchRange(2, 0, 30),
        ];
        Assert.False(residency.Plan(Segments(null, null), unordered, 200, 60).Valid);

        // Duplicate roots.
        WorldAvatarMeshSegment[] duplicate =
        [
            new WorldAvatarMeshSegment(AvatarA, 1, 0, 100, null),
            new WorldAvatarMeshSegment(AvatarB, 1, 100, 100, null),
        ];
        Assert.False(residency.Plan(duplicate, Batches, 200, 90).Valid);
    }

    [Fact]
    public void ClearDropsEveryRangeAndForcesARepack()
    {
        var keyA = new object();
        var keyB = new object();
        var residency = Repacked(keyA, keyB);

        residency.Clear();

        Assert.False(residency.HasStorage);
        Assert.Equal(0, residency.ResidentSegments);
        var plan = residency.Plan(Segments(keyA, keyB), Batches, 200, 90);
        Assert.Equal(0, plan.ReusedSegments);
        Assert.False(residency.TryPlaceIncremental(plan, 0.5));
    }

    [Fact]
    public void RebaseMovesIndicesToTheArenaAndRejectsForeignVertices()
    {
        uint[] source = [100, 101, 199];
        var destination = new uint[3];

        Assert.True(WorldAvatarArenaResidency.TryRebaseIndices(source, destination, 100, 100, 5000));
        Assert.Equal(new uint[] { 5000, 5001, 5099 }, destination);

        // Indices below or past the segment belong to another avatar.
        Assert.False(WorldAvatarArenaResidency.TryRebaseIndices([99], new uint[1], 100, 100, 0));
        Assert.False(WorldAvatarArenaResidency.TryRebaseIndices([200], new uint[1], 100, 100, 0));
    }

    [Fact]
    public void RepackCapacityLeavesSlackAboveTheMinimum()
    {
        Assert.Equal(1000, WorldAvatarArenaResidency.RepackCapacity(100, 1000));
        Assert.Equal(3000, WorldAvatarArenaResidency.RepackCapacity(2000, 1000));
    }

    [Fact]
    public void CommitsPublishTheResidentKeysAndClearRetractsThem()
    {
        var keyA = new object();
        var keyB = new object();
        var residency = new WorldAvatarArenaResidency(2);
        Assert.Null(residency.ResidentVertexCounts);

        residency = Repacked(keyA, keyB);
        var published = residency.ResidentVertexCounts;
        Assert.NotNull(published);
        Assert.Equal(2, published!.Count);
        Assert.Equal(100, published[keyA]);
        Assert.Equal(100, published[keyB]);

        // An incremental commit republishes a fresh snapshot: the replaced key leaves, the new one joins,
        // and the snapshot a worker already captured is not mutated under it.
        var keyB2 = new object();
        var plan = residency.Plan(Segments(keyA, keyB2), Batches, 200, 90);
        Assert.True(residency.TryPlaceIncremental(plan, 0.5));
        residency.CommitIncremental(plan);
        var republished = residency.ResidentVertexCounts!;
        Assert.True(republished.ContainsKey(keyA));
        Assert.True(republished.ContainsKey(keyB2));
        Assert.False(republished.ContainsKey(keyB));
        Assert.True(published.ContainsKey(keyB));

        residency.Clear();
        Assert.Null(residency.ResidentVertexCounts);
    }

    [Fact]
    public void PackingSkipsOnlyResidentSegmentsWhenTheUploadWillBeIncremental()
    {
        var keyA = new object();
        var keyB = new object();
        var resident = new Dictionary<object, int>(ReferenceEqualityComparer.Instance) { [keyA] = 100 };

        // A resident and B changed: half the vertices change, within a 0.5 repack fraction.
        var skip = WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 200, resident, 0.5);
        Assert.Equal(new[] { true, false, false }, skip);

        // Region-space vertices are rebuilt every time and count as changed: 110 of 210 exceeds half.
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB, 10), 210, resident, 0.5));

        // A stricter threshold predicts a repack, which writes every vertex: pack them all.
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 200, resident, 0.4));

        // Nothing resident or nothing matching: pack everything.
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 200, null, 0.5));
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(new object(), keyB), 200, resident, 1.0));
    }

    [Fact]
    public void ZeroRepackFractionRepacksAnyChangeAndNeverSkipsPackingThen()
    {
        var keyA = new object();
        var keyB = new object();
        var residency = Repacked(keyA, keyB);

        // One avatar changed: always-repack refuses the incremental placement and nothing may be skipped.
        var changed = residency.Plan(Segments(keyA, new object()), Batches, 200, 90);
        Assert.False(residency.TryPlaceIncremental(changed, 0.0));
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, new object()), 200, residency.ResidentVertexCounts, 0.0));

        // Nothing changed: the placement writes nothing, so every slice may stay unpacked.
        var unchanged = residency.Plan(Segments(keyA, keyB), Batches, 200, 90);
        Assert.Equal(0, unchanged.UploadVertices);
        Assert.True(residency.TryPlaceIncremental(unchanged, 0.0));
        Assert.Equal(
            new[] { true, true, false },
            WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 200, residency.ResidentVertexCounts, 0.0));
    }

    [Fact]
    public void PackingNeverSkipsReshapedDuplicateOrNonTilingSegments()
    {
        var keyA = new object();
        var keyB = new object();
        var resident = new Dictionary<object, int>(ReferenceEqualityComparer.Instance) { [keyA] = 100, [keyB] = 90 };

        // B's resident range has a different vertex count: it is rebuilt content and must be packed.
        Assert.Equal(new[] { true, false, false }, WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 200, resident, 1.0));

        // The same key twice: only the first occurrence can reuse the resident range.
        WorldAvatarMeshSegment[] duplicate =
        [
            new WorldAvatarMeshSegment(AvatarA, 1, 0, 100, keyA),
            new WorldAvatarMeshSegment(AvatarB, 2, 100, 100, keyA),
        ];
        Assert.Equal(new[] { true, false }, WorldAvatarArenaResidency.SelectSkippablePacking(duplicate, 200, resident, 1.0));

        // Segments that do not tile the vertices cannot be trusted to cover every packed byte.
        WorldAvatarMeshSegment[] gap =
        [
            new WorldAvatarMeshSegment(AvatarA, 1, 0, 100, keyA),
            new WorldAvatarMeshSegment(AvatarB, 2, 120, 80, keyB),
        ];
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(gap, 200, resident, 1.0));
        Assert.Null(WorldAvatarArenaResidency.SelectSkippablePacking(Segments(keyA, keyB), 250, resident, 1.0));
    }

    [Fact]
    public void SwappedEqualSizedBatchesWithDifferentMaterialsAreNotReused()
    {
        // A9: A's two batches have equal counts; when their order swaps the resident ranges would draw
        // each other's triangles, so the segment must upload again.
        var skin = new object();
        var hair = new object();
        var keyA = new object();
        var keyB = new object();
        WorldAvatarBatchRange[] first =
        [
            new WorldAvatarBatchRange(1, 0, 30, skin),
            new WorldAvatarBatchRange(2, 30, 30, skin),
            new WorldAvatarBatchRange(1, 60, 30, hair),
        ];
        WorldAvatarBatchRange[] swapped =
        [
            new WorldAvatarBatchRange(1, 0, 30, hair),
            new WorldAvatarBatchRange(2, 30, 30, skin),
            new WorldAvatarBatchRange(1, 60, 30, skin),
        ];
        var residency = new WorldAvatarArenaResidency(2);
        var plan = residency.Plan(Segments(keyA, keyB), first, 200, 90);
        Assert.True(plan.Valid);
        residency.CommitRepack(plan, 300, 200);

        var same = residency.Plan(Segments(keyA, keyB), first, 200, 90);
        Assert.Equal(2, same.ReusedSegments);

        var reordered = residency.Plan(Segments(keyA, keyB), swapped, 200, 90);
        Assert.Equal(1, reordered.ReusedSegments);
        Assert.True(reordered.Upload[0]);
    }
}

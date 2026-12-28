using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMeshSkinPaletteTests
{
    [Fact]
    public void AlternateBindTranslationsOverrideTheShapeDistortedJoint()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var skeleton = definition.Skeleton;
        var pelvis = skeleton.IndexOf("mPelvis");
        var restPose = skeleton.CreatePose();
        var inverseBind = Invert(restPose.WorldMatrices[pelvis]);

        // Move the pelvis away from its rest position, as a shape slider's skeletal distortion can do.
        var offsets = new Vector3[skeleton.Bones.Count];
        offsets[pelvis] = new Vector3(0, 0, -0.5f);
        var baseSkin = new WorldMeshSkin(["mPelvis"], [inverseBind], Matrix4x4.Identity);
        var alternateSkin = baseSkin with
        {
            AltInverseBindMatrices =
            [
                Matrix4x4.CreateTranslation(skeleton.Bones[pelvis].Position + new Vector3(0, 0, 0.01f)),
            ],
        };

        var overrides = SecondLifeJointOverrides.Build(definition, [(Guid.NewGuid(), alternateSkin)]);
        var withOverrides = WorldMeshSkinPalette.Build(skeleton, baseSkin, skeleton.CreatePose(offsets, jointOverrides: overrides));
        var withoutOverrides = WorldMeshSkinPalette.Build(skeleton, baseSkin, skeleton.CreatePose(offsets));

        AssertMatrixNear(Matrix4x4.CreateTranslation(0, 0, 0.01f), withOverrides[0], 0.0001f);
        Assert.True(
            MatrixDistance(withoutOverrides[0], Matrix4x4.Identity) > 0.01f,
            "The distorted pose should not produce a bind-pose palette without joint overrides.");
    }

    [Fact]
    public void PelvisOffsetTranslatesTheSkinnedResult()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var skeleton = definition.Skeleton;
        var pelvis = skeleton.IndexOf("mPelvis");
        var restPose = skeleton.CreatePose();
        var inverseBind = Invert(restPose.WorldMatrices[pelvis]);
        var skin = new WorldMeshSkin(["mPelvis"], [inverseBind], Matrix4x4.Identity)
        {
            AltInverseBindMatrices = [Matrix4x4.CreateTranslation(skeleton.Bones[pelvis].Position)],
            PelvisOffset = 0.25f,
        };

        var overrides = SecondLifeJointOverrides.Build(definition, [(Guid.NewGuid(), skin)]);
        var palette = WorldMeshSkinPalette.Build(skeleton, skin, skeleton.CreatePose(jointOverrides: overrides));

        var translated = Vector3.Transform(Vector3.Zero, palette[0]);
        Assert.InRange(translated.Z, 0.2499f, 0.2501f);
    }

    [Fact]
    public void RiggedSlotComposesTheSameMatrixFromAPublishedPose()
    {
        var definition = SecondLifeAvatarGeometryBuilder.Definition;
        var skeleton = definition.Skeleton;
        var pelvis = skeleton.IndexOf("mPelvis");
        var offsets = new Vector3[skeleton.Bones.Count];
        offsets[pelvis] = new Vector3(0.1f, -0.2f, 0.3f);
        var pose = skeleton.CreatePose(offsets);
        var inverseBind = Invert(skeleton.CreatePose().WorldMatrices[pelvis]);
        var skin = new WorldMeshSkin(["mPelvis"], [inverseBind], Matrix4x4.Identity);
        var expected = WorldMeshSkinPalette.Build(skeleton, skin, pose)[0];

        var avatarId = Guid.NewGuid();
        var layout = new WorldSkinLayout(
            [avatarId],
            [WorldAvatarRoot.Identity],
            [
                new WorldSkinSlot(WorldSkinSlotKind.Rigged, avatarId, Guid.NewGuid(), 0, Matrix4x4.Identity)
                {
                    BindBoneIndex = pelvis,
                    InverseBind = inverseBind,
                },
            ]);
        var frame = new WorldAvatarSkinFrame(
            new Dictionary<Guid, WorldAvatarRoot>(),
            new Dictionary<Guid, Matrix4x4[]>(),
            new Dictionary<Guid, Matrix4x4>(),
            new Dictionary<Guid, Matrix4x4[]>(),
            1)
        {
            Poses = new Dictionary<Guid, SecondLifeSkeletonPose> { [avatarId] = pose },
        };
        var data = new float[WorldSkinPalette.FloatCountFor(layout.MatrixCount)];
        WorldSkinPalette.WriteSlots(data, layout, frame);
        var actual = WorldSkinPalette.Read(data, layout.FirstSlot);
        AssertMatrixNear(expected, actual, 0.0001f);
    }

    [Fact]
    public void APoseBufferForgetsAShapeThatChanged()
    {
        var skeleton = SecondLifeAvatarGeometryBuilder.Skeleton;
        var buffer = skeleton.CreatePoseBuffer();
        var shape = Enumerable.Repeat((byte)40, 218).ToArray();
        var worn = new Dictionary<int, float> { [33] = 1.5f };
        var physics = new Dictionary<int, float> { [33] = -1f };

        void Check(byte[] parameters, Dictionary<int, float>? weights, Dictionary<int, float>? driven)
        {
            var fresh = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(parameters, null, driven, weights);
            for (var pass = 0; pass < 2; pass++)
            {
                SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(buffer, parameters, null, driven, weights);
                Assert.Equal(fresh.WorldMatrices, buffer.WorldMatrices);
                Assert.Equal(fresh.LocalScales, buffer.LocalScales);
            }
        }

        Check(shape, null, null);
        Check(shape, worn, null);
        var plain = buffer.WorldMatrices.ToArray();
        Check(shape, worn, physics);
        Assert.NotEqual(plain, buffer.WorldMatrices);

        // Written in place, as the physics of the body does
        physics[33] = 2f;
        Check(shape, worn, physics);

        // The same array with another shape in it
        shape[0] = 255;
        shape[1] = 0;
        Check(shape, worn, null);
        Check([], null, null);
    }

    [Fact]
    public void BuildPoseDefaultIntoReusesThePoseArrays()
    {
        var scratch = SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
        var fresh = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, null);
        SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(scratch, ReadOnlySpan<byte>.Empty, null);
        Assert.Equal(fresh.LocalPositions, scratch.LocalPositions);
        Assert.Equal(fresh.LocalScales, scratch.LocalScales);
        Assert.Equal(fresh.WorldMatrices, scratch.WorldMatrices);

        // A second population over a dirtied scratch pose must produce the same result again.
        scratch.LocalPositions[0] = new Vector3(999, 999, 999);
        scratch.WorldMatrices[^1] = new Matrix4x4();
        SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(scratch, ReadOnlySpan<byte>.Empty, null);
        Assert.Equal(fresh.WorldMatrices, scratch.WorldMatrices);
    }

    [Fact]
    public void PublishedPoseCopiesOnlyWorldMatrices()
    {
        var scratch = SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
        SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(scratch, ReadOnlySpan<byte>.Empty, null);
        var published = SecondLifeSkeletonPose.CreatePublished(scratch);
        Assert.Equal(scratch.WorldMatrices, published.WorldMatrices);
        Assert.NotSame(scratch.WorldMatrices, published.WorldMatrices);
        Assert.Empty(published.LocalPositions);
        Assert.Empty(published.LocalScales);
        Assert.Empty(published.LocalRotations);
        Assert.Empty(published.WorldPositions);
        Assert.Empty(published.WorldRotations);

        // Re-populating the tick scratch must not alter the published matrix snapshot.
        var original = published.WorldMatrices[^1];
        scratch.WorldMatrices[^1] = new Matrix4x4();
        Assert.Equal(original, published.WorldMatrices[^1]);

        var buffer = SecondLifeSkeletonPose.CreatePublishedBuffer(scratch.WorldMatrices.Length);
        scratch.WorldMatrices.AsSpan().CopyTo(buffer.WorldMatrices);
        Assert.Equal(scratch.WorldMatrices, buffer.WorldMatrices);
        Assert.Empty(buffer.LocalPositions);
        Assert.Empty(buffer.WorldRotations);
    }

    [Fact]
    public void AttachReusesThePaletteBufferAcrossLayouts()
    {
        var objectId = Guid.NewGuid();
        var layout = new WorldSkinLayout(
            new List<Guid> { Guid.Empty, Guid.NewGuid() },
            new List<WorldAvatarRoot>
            {
                WorldAvatarRoot.Identity,
                new(Vector3.One, Quaternion.Identity, Vector3.One, Vector3.Zero, Vector3.Zero, 0, false),
            },
            new List<WorldSkinSlot>
            {
                new(WorldSkinSlotKind.Fixed, Guid.Empty, objectId, 0, Matrix4x4.CreateTranslation(1, 2, 3)),
            });
        var state = new WorldSkinPaletteState();
        state.Attach(layout);
        var buffer = state.Data;
        Assert.Equal(WorldSkinPalette.CreateFallbackPalette(layout), buffer);

        var changed = layout with
        {
            Slots = new List<WorldSkinSlot>
            {
                new(WorldSkinSlotKind.Fixed, Guid.Empty, objectId, 0, Matrix4x4.CreateTranslation(4, 5, 6)),
            },
        };
        state.Attach(changed);
        Assert.Same(buffer, state.Data);
        Assert.Equal(WorldSkinPalette.CreateFallbackPalette(changed), state.Data);
    }

    [Fact]
    public void Resting_remote_root_follows_a_region_crossing_shift_without_a_new_update()
    {
        // AV1: a crossing re-bases the scene by 256 m but a resting neighbour sends no new update, so its motion
        // timestamp is unchanged. The presented root must still move with the shifted scene.
        var avatarId = Guid.NewGuid();
        var stamp = System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency;
        var before = new WorldAvatarRoot(new Vector3(2, 254, 40), Quaternion.Identity, Vector3.One, Vector3.Zero, Vector3.Zero, stamp, false);
        var layout = new WorldSkinLayout(
            new List<Guid> { Guid.Empty, avatarId },
            new List<WorldAvatarRoot> { WorldAvatarRoot.Identity, before },
            new List<WorldSkinSlot>());
        var state = new WorldSkinPaletteState();
        state.Attach(layout);
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        state.Advance(Frame(avatarId, before, 1), Guid.Empty, null, now, 1 / 60.0);
        Assert.True(state.TryGetRootMatrix(avatarId, out var first));
        Assert.Equal(254f, first.Translation.Y, 3);

        var shifted = before with { Position = before.Position - new Vector3(0, 256, 0) };
        state.Advance(Frame(avatarId, shifted, 2), Guid.Empty, null, now, 1 / 60.0);
        Assert.True(state.TryGetRootMatrix(avatarId, out var second));
        Assert.Equal(-2f, second.Translation.Y, 3);

        static WorldAvatarSkinFrame Frame(Guid id, WorldAvatarRoot root, long version) => WorldAvatarSkinFrame.Empty with
        {
            Roots = new Dictionary<Guid, WorldAvatarRoot> { [id] = root },
            Version = version,
        };
    }

    [Fact]
    public void BuildPoseDefaultIntoRepeatedCallsDoNotAllocate()
    {
        var pose = SecondLifeAvatarGeometryBuilder.CreateDefaultPose();
        SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(pose, ReadOnlySpan<byte>.Empty, null);
        // A per-call allocation shows in every window; a one-off runtime cost (tier-up of the method while the
        // parallel suite loads the machine, seen once as 4328 bytes) shows in one window only.
        var allocated = long.MaxValue;
        for (var window = 0; window < 3 && allocated != 0; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                SecondLifeAvatarGeometryBuilder.BuildPoseDefaultInto(pose, ReadOnlySpan<byte>.Empty, null);
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(allocated == 0, $"BuildPoseDefaultInto allocated {allocated} bytes over 100 calls in each of three windows.");
    }

    private static Matrix4x4 Invert(Matrix4x4 matrix)
    {
        Assert.True(Matrix4x4.Invert(matrix, out var inverse));
        return inverse;
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
    {
        Assert.True(
            MatrixDistance(expected, actual) <= tolerance,
            $"Expected {expected} but found {actual}.");
    }

    private static float MatrixDistance(Matrix4x4 left, Matrix4x4 right)
    {
        var distance = 0f;
        distance = MathF.Max(distance, MathF.Abs(left.M11 - right.M11));
        distance = MathF.Max(distance, MathF.Abs(left.M12 - right.M12));
        distance = MathF.Max(distance, MathF.Abs(left.M13 - right.M13));
        distance = MathF.Max(distance, MathF.Abs(left.M14 - right.M14));
        distance = MathF.Max(distance, MathF.Abs(left.M21 - right.M21));
        distance = MathF.Max(distance, MathF.Abs(left.M22 - right.M22));
        distance = MathF.Max(distance, MathF.Abs(left.M23 - right.M23));
        distance = MathF.Max(distance, MathF.Abs(left.M24 - right.M24));
        distance = MathF.Max(distance, MathF.Abs(left.M31 - right.M31));
        distance = MathF.Max(distance, MathF.Abs(left.M32 - right.M32));
        distance = MathF.Max(distance, MathF.Abs(left.M33 - right.M33));
        distance = MathF.Max(distance, MathF.Abs(left.M34 - right.M34));
        distance = MathF.Max(distance, MathF.Abs(left.M41 - right.M41));
        distance = MathF.Max(distance, MathF.Abs(left.M42 - right.M42));
        distance = MathF.Max(distance, MathF.Abs(left.M43 - right.M43));
        distance = MathF.Max(distance, MathF.Abs(left.M44 - right.M44));
        return distance;
    }
}

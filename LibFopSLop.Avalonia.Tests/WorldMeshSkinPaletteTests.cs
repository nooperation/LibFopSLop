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

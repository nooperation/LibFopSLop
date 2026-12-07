using System.Numerics;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests;

public sealed class WorldMeshSkinPaletteTests
{
    [Fact]
    public void AlternateBindTranslationsRestoreTheBindPosePalette()
    {
        var skeleton = SecondLifeSkeleton.LoadDefault();
        var pelvis = skeleton.IndexOf("mPelvis");
        var restPose = skeleton.CreatePose();
        var inverseBind = Invert(restPose.WorldMatrices[pelvis]);

        // Move the pelvis away from its rest position, as an animation position key can do.
        var displacedPositions = (Vector3[])restPose.LocalPositions.Clone();
        displacedPositions[pelvis] = Vector3.Zero;
        var displaced = skeleton.CreatePose(
            positionOverrides: displacedPositions,
            rotationOverrides: restPose.LocalRotations);
        var baseSkin = new WorldMeshSkin(["mPelvis"], [inverseBind], Matrix4x4.Identity);
        var alternateSkin = baseSkin with
        {
            AltInverseBindMatrices =
            [
                Matrix4x4.CreateTranslation(skeleton.Bones[pelvis].Position),
            ],
        };

        var withAlternate = WorldMeshSkinPalette.Build(skeleton, alternateSkin, displaced);
        var withoutAlternate = WorldMeshSkinPalette.Build(skeleton, baseSkin, displaced);

        AssertMatrixNear(Matrix4x4.Identity, withAlternate[0], 0.0001f);
        Assert.True(
            MatrixDistance(withoutAlternate[0], Matrix4x4.Identity) > 0.01f,
            "The displaced pose should not produce a bind-pose palette without alternate matrices.");
    }

    [Fact]
    public void PelvisOffsetTranslatesTheSkinnedResult()
    {
        var skeleton = SecondLifeSkeleton.LoadDefault();
        var pelvis = skeleton.IndexOf("mPelvis");
        var restPose = skeleton.CreatePose();
        var inverseBind = Invert(restPose.WorldMatrices[pelvis]);
        var skin = new WorldMeshSkin(["mPelvis"], [inverseBind], Matrix4x4.Identity)
        {
            PelvisOffset = 0.25f,
        };

        var palette = WorldMeshSkinPalette.Build(skeleton, skin, restPose);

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

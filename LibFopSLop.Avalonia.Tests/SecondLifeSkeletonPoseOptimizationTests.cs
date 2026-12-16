using System.Numerics;
using LibFopSLop.Avalonia.Character;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// The per-tick pose path: cached rest rotations and the direct scale/rotation/translation composition must
    /// reproduce the original matrix-product formulation.
    /// </summary>
    public sealed class SecondLifeSkeletonPoseOptimizationTests
    {
        [Fact]
        public void ComposeScaleRotationTranslationMatchesTheProductForm()
        {
            var random = new Random(8);
            for (var sample = 0; sample < 300; sample++)
            {
                var scale = new Vector3(Next(random), Next(random), Next(random)) * 3f;
                var translation = new Vector3(Next(random), Next(random), Next(random)) * 20f;
                // Arbitrary matrices too (overrides need not be pure rotations), not only rotations.
                var rotation = sample % 2 == 0
                    ? Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(Next(random), Next(random), Next(random), Next(random) + 0.1f)))
                    : new Matrix4x4(
                        Next(random), Next(random), Next(random), Next(random),
                        Next(random), Next(random), Next(random), Next(random),
                        Next(random), Next(random), Next(random), Next(random),
                        Next(random), Next(random), Next(random), Next(random));

                var expected = Matrix4x4.CreateScale(scale) * rotation * Matrix4x4.CreateTranslation(translation);
                var actual = SecondLifeSkeleton.ComposeScaleRotationTranslation(scale, rotation, translation);
                AssertMatrixClose(expected, actual, 0.00001f);
            }
        }

        [Fact]
        public void RestRotationIsTheCachedEulerRotation()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            foreach (var bone in skeleton.Bones)
            {
                Assert.Equal(SecondLifeSkeleton.CreateRotation(bone.RotationDegrees), bone.RestRotation);
            }
        }

        [Fact]
        public void PoseWorldMatricesMatchTheProductFormForTheDefaultSkeleton()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var random = new Random(2);
            var scaleOffsets = skeleton.Bones.Select(_ => new Vector3(Next(random), Next(random), Next(random)) * 0.1f).ToArray();
            var positionOffsets = skeleton.Bones.Select(_ => new Vector3(Next(random), Next(random), Next(random)) * 0.02f).ToArray();
            var pose = skeleton.CreatePose(positionOffsets, scaleOffsets);

            for (var index = 0; index < skeleton.Bones.Count; index++)
            {
                var bone = skeleton.Bones[index];
                Assert.Equal(bone.RestRotation, pose.LocalRotations[index]);
                var expected = Matrix4x4.CreateScale(pose.LocalScales[index])
                    * pose.WorldRotations[index]
                    * Matrix4x4.CreateTranslation(pose.WorldPositions[index]);
                AssertMatrixClose(expected, pose.WorldMatrices[index], 0.00001f);
            }
        }

        private static float Next(Random random)
        {
            return (float)(random.NextDouble() * 2 - 1);
        }

        private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual, float tolerance)
        {
            for (var row = 0; row < 4; row++)
            {
                for (var column = 0; column < 4; column++)
                {
                    var difference = MathF.Abs(expected[row, column] - actual[row, column]);
                    Assert.True(difference <= tolerance, $"[{row},{column}] expected {expected[row, column]} got {actual[row, column]}");
                }
            }
        }

        [Fact]
        public void AvatarRootMatrixMatchesTheScaleRotationTranslationProduct()
        {
            var random = new Random(23);
            for (var sample = 0; sample < 200; sample++)
            {
                var position = new Vector3(random.NextSingle() * 256, random.NextSingle() * 256, random.NextSingle() * 4000);
                var rotation = new Quaternion(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
                var scale = new Vector3(0.1f + random.NextSingle() * 3, 0.1f + random.NextSingle() * 3, 0.1f + random.NextSingle() * 3);
                var expected = Matrix4x4.CreateScale(scale)
                    * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation))
                    * Matrix4x4.CreateTranslation(position);
                Assert.Equal(expected, LibFopSLop.Avalonia.World.WorldAvatarRoot.CreateMatrix(position, rotation, scale));
            }
        }
    }
}

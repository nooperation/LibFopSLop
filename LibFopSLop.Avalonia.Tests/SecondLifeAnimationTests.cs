using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SecondLifeAnimationTests
    {
        [Fact]
        public void DecoderReadsJointCurvesAndSamplesThem()
        {
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90));

            Assert.Equal(1, animation.BasePriority);
            Assert.Equal(2, animation.Duration);
            Assert.True(animation.Loop);
            var joint = Assert.Single(animation.Joints);
            Assert.Equal("mPelvis", joint.JointName);
            Assert.Equal(4, joint.Priority);
            Assert.Equal(2, joint.RotationKeys.Count);

            var skeleton = SecondLifeSkeleton.LoadDefault();
            var sample = animation.Sample(skeleton, 1);
            var pelvis = skeleton.IndexOf("mPelvis");
            var rotation = Assert.NotNull(sample.RotationFor(pelvis));

            // Halfway between identity and 90 degrees about Z is 45 degrees.
            Assert.InRange(MathF.Abs(rotation.Z), 0.37f, 0.40f);
            Assert.InRange(MathF.Abs(rotation.W), 0.91f, 0.93f);
        }

        [Fact]
        public void AnimationTimeLoopsBetweenTheLoopPoints()
        {
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90));

            Assert.Equal(1.5f, animation.ResolveTime(1.5f), 3);
            Assert.Equal(0.5f, animation.ResolveTime(2.5f), 3);
        }

        [Fact]
        public void GeometryBuilderAppliesAnimatedJointRotations()
        {
            var options = new SecondLifeAvatarGeometryOptions
            {
                IncludeHair = false,
                IncludeSkirt = false,
                IncludeEyes = false,
            };
            var baseline = SecondLifeAvatarGeometryBuilder.BuildDefault(ReadOnlySpan<byte>.Empty, options);
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90));
            var animated = SecondLifeAvatarGeometryBuilder.BuildDefault(
                ReadOnlySpan<byte>.Empty,
                options,
                animation,
                animationTime: 2);

            Assert.Equal(baseline.VertexCount, animated.VertexCount);
            var moved = 0;
            for (var index = 0; index < baseline.VertexCount; index++)
            {
                if (Vector3.DistanceSquared(baseline.Positions[index], animated.Positions[index]) > 0.01f)
                {
                    moved++;
                }
            }

            Assert.True(moved > baseline.VertexCount / 2);
        }

        [Fact]
        public void PositionKeysOffsetTheRestPoseInsteadOfReplacingIt()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(0));
            var sample = animation.Sample(skeleton, 0);
            var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, sample);
            var pelvis = skeleton.IndexOf("mPelvis");

            Assert.InRange(pose.WorldPositions[pelvis].Z, 1.0f, 1.1f);
        }

        [Fact]
        public void InvalidAnimationVersionIsRejected()
        {
            var bytes = CreatePelvisRotationAnimation(90);
            bytes[0] = 99;
            bytes[1] = 0;

            Assert.Throws<InvalidDataException>(() => SecondLifeAnimation.Load(bytes));
        }

        private static byte[] CreatePelvisRotationAnimation(float degrees)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write((ushort)1);
            writer.Write((ushort)0);
            writer.Write(1);
            writer.Write(2f);
            writer.Write((byte)0);
            writer.Write(0f);
            writer.Write(2f);
            writer.Write(1);
            writer.Write(0f);
            writer.Write(0f);
            writer.Write((uint)0);
            writer.Write((uint)1);

            writer.Write(Encoding.UTF8.GetBytes("mPelvis"));
            writer.Write((byte)0);
            writer.Write(4);

            writer.Write(2);
            writer.Write((ushort)0);
            writer.Write((ushort)32767);
            writer.Write((ushort)32767);
            writer.Write((ushort)32767);
            writer.Write((ushort)ushort.MaxValue);
            writer.Write(EncodeUnit(0));
            writer.Write(EncodeUnit(0));
            writer.Write(EncodeUnit(MathF.Sin(degrees * MathF.PI / 360f)));

            writer.Write(1);
            writer.Write((ushort)0);
            writer.Write(EncodeRange(0, -5, 5));
            writer.Write(EncodeRange(0, -5, 5));
            writer.Write(EncodeRange(0, -5, 5));

            writer.Write(0);
            writer.Flush();
            return stream.ToArray();
        }

        private static ushort EncodeUnit(float value)
        {
            return EncodeRange(value, -1, 1);
        }

        private static ushort EncodeRange(float value, float minimum, float maximum)
        {
            var normalized = (value - minimum) / (maximum - minimum);
            return (ushort)Math.Clamp(MathF.Round(normalized * ushort.MaxValue), 0, ushort.MaxValue);
        }
    }
}

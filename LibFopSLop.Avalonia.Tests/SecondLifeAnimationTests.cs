using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SecondLifeAnimationTests
    {
        [Fact]
        public void DecoderReadsTheHandPoseHeader()
        {
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90, handPose: 11));

            // LLKeyframeMotion reads hand_pose as a U32; 11 is HAND_POSE_TYPING.
            Assert.Equal(11u, animation.HandPose);
            Assert.Equal("typing", SecondLifeAnimation.HandPoseNames[animation.HandPose]);
        }

        [Fact]
        public void MaxPriorityIncludesJointPriorities()
        {
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90));
            var skeleton = SecondLifeSkeleton.LoadDefault();

            // The helper's base priority is 1 and its mPelvis joint priority is 4; LLKeyframeMotion
            // ranks hand poses by this maximum.
            Assert.Equal(4, animation.GetMaxPriority(skeleton));
        }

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
        public void PositionKeysReplaceTheRestPose()
        {
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(0));
            var sample = animation.Sample(skeleton, 0);
            var pose = SecondLifeAvatarGeometryBuilder.BuildPoseDefault(ReadOnlySpan<byte>.Empty, sample);
            var pelvis = skeleton.IndexOf("mPelvis");

            // The encoded key is (0,0,0): parent-relative joint positions replace the rest position.
            Assert.InRange(pose.WorldPositions[pelvis].Z, -0.001f, 0.001f);
        }

        [Fact]
        public void AnimationWeightEasesInAndOut()
        {
            var looping = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90, easeIn: 1f));
            Assert.Equal(0f, looping.GetBlendWeight(-0.1f));
            Assert.Equal(0f, looping.GetBlendWeight(0f), 3);
            Assert.InRange(looping.GetBlendWeight(0.5f), 0.49f, 0.51f);
            Assert.Equal(1f, looping.GetBlendWeight(1f), 3);
            Assert.Equal(1f, looping.GetBlendWeight(5f), 3);

            var oneShot = SecondLifeAnimation.Load(
                CreatePelvisRotationAnimation(90, loop: false, easeOut: 1f));
            Assert.Equal(1f, oneShot.GetBlendWeight(2f), 3);
            Assert.InRange(oneShot.GetBlendWeight(2.5f), 0.49f, 0.51f);
            Assert.Equal(0f, oneShot.GetBlendWeight(3f), 3);
        }

        [Fact]
        public void FadingGestureBlendsOverTheBasePose()
        {
            var animation = SecondLifeAnimation.Load(CreatePelvisRotationAnimation(90));
            var skeleton = SecondLifeSkeleton.LoadDefault();
            var pelvis = skeleton.IndexOf("mPelvis");
            var priorities = animation.GetJointPriorities(skeleton);
            var basePose = animation.Sample(skeleton, 0);
            var gesture = animation.Sample(skeleton, 1);

            var fading = SecondLifeAnimation.Blend(
            [
                (basePose, priorities, 1f),
                (gesture, priorities, 0.5f),
            ]);
            Assert.NotNull(fading);
            var fadingRotation = Assert.NotNull(fading.RotationFor(pelvis));
            // 45 degrees at half weight over the identity base pose is 22.5 degrees.
            Assert.InRange(MathF.Abs(fadingRotation.Z), 0.18f, 0.20f);

            var full = SecondLifeAnimation.Blend(
            [
                (basePose, priorities, 1f),
                (gesture, priorities, 1f),
            ]);
            Assert.NotNull(full);
            var fullRotation = Assert.NotNull(full.RotationFor(pelvis));
            Assert.InRange(MathF.Abs(fullRotation.Z), 0.37f, 0.40f);
        }

        [Fact]
        public void InvalidAnimationVersionIsRejected()
        {
            var bytes = CreatePelvisRotationAnimation(90);
            bytes[0] = 99;
            bytes[1] = 0;

            Assert.Throws<InvalidDataException>(() => SecondLifeAnimation.Load(bytes));
        }

        private static byte[] CreatePelvisRotationAnimation(
            float degrees,
            bool loop = true,
            float easeIn = 0f,
            float easeOut = 0f,
            uint handPose = 0)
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
            writer.Write(loop ? 1 : 0);
            writer.Write(easeIn);
            writer.Write(easeOut);
            writer.Write(handPose);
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

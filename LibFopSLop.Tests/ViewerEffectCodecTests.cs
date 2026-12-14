using System.Buffers.Binary;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ViewerEffectCodecTests
    {
        [Fact]
        public void PointAtTypeDataMatchesTheOfficialLayout()
        {
            var source = Guid.NewGuid();
            var target = Guid.NewGuid();

            var data = SimMessages.PointAtEffectData(
                source,
                target,
                1.25,
                -2.5,
                3.75,
                SimMessages.PointAtTargetSelect);

            // llhudeffectpointat.cpp: source at 0, target at 16, Vector3d at 32, type at 56.
            Assert.Equal(SimMessages.PointAtEffectDataTypeSize, data.Length);
            Assert.Equal(57, data.Length);
            Assert.Equal(source.ToByteArray(bigEndian: true), data.AsSpan(0, 16).ToArray());
            Assert.Equal(target.ToByteArray(bigEndian: true), data.AsSpan(16, 16).ToArray());
            Assert.Equal(1.25, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(32)));
            Assert.Equal(-2.5, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(40)));
            Assert.Equal(3.75, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(48)));
            Assert.Equal(SimMessages.PointAtTargetSelect, data[56]);

            Assert.True(SimMessages.TryReadPointAtEffectData(
                data,
                out var readSource,
                out var readTarget,
                out var x,
                out var y,
                out var z,
                out var targetType));
            Assert.Equal(source, readSource);
            Assert.Equal(target, readTarget);
            Assert.Equal(1.25, x);
            Assert.Equal(-2.5, y);
            Assert.Equal(3.75, z);
            Assert.Equal(SimMessages.PointAtTargetSelect, targetType);
        }

        [Fact]
        public void LookAtTypeDataMatchesTheOfficialLayout()
        {
            var source = Guid.NewGuid();
            var target = Guid.NewGuid();

            var data = SimMessages.LookAtEffectData(
                source,
                target,
                4.5,
                -6.25,
                7.75,
                SimMessages.LookAtTargetFocus);

            // llhudeffectlookat.cpp: source at 0, target at 16, Vector3d at 32, type at 56.
            Assert.Equal(SimMessages.LookAtEffectDataTypeSize, data.Length);
            Assert.Equal(57, data.Length);
            Assert.Equal(source.ToByteArray(bigEndian: true), data.AsSpan(0, 16).ToArray());
            Assert.Equal(target.ToByteArray(bigEndian: true), data.AsSpan(16, 16).ToArray());
            Assert.Equal(4.5, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(32)));
            Assert.Equal(-6.25, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(40)));
            Assert.Equal(7.75, BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(48)));
            Assert.Equal(SimMessages.LookAtTargetFocus, data[56]);

            Assert.True(SimMessages.TryReadLookAtEffectData(
                data,
                out var readSource,
                out var readTarget,
                out var x,
                out var y,
                out var z,
                out var lookAtType));
            Assert.Equal(source, readSource);
            Assert.Equal(target, readTarget);
            Assert.Equal(4.5, x);
            Assert.Equal(-6.25, y);
            Assert.Equal(7.75, z);
            Assert.Equal(SimMessages.LookAtTargetFocus, lookAtType);
        }

        [Fact]
        public void ResetSkeletonTypeDataMatchesTheOfficialLayout()
        {
            var target = Guid.NewGuid();

            var data = SimMessages.ResetSkeletonEffectData(target, resetAnimations: true);

            // llhudeffectresetskeleton.cpp: target UUID at 0, reset-animations flags at 16.
            Assert.Equal(SimMessages.ResetSkeletonEffectDataTypeSize, data.Length);
            Assert.Equal(17, data.Length);
            Assert.Equal(target.ToByteArray(bigEndian: true), data.AsSpan(0, 16).ToArray());
            Assert.Equal(1, data[16]);

            Assert.True(SimMessages.TryReadResetSkeletonEffectData(data, out var readTarget, out var readAnimations));
            Assert.Equal(target, readTarget);
            Assert.True(readAnimations);

            Assert.True(SimMessages.TryReadResetSkeletonEffectData(
                SimMessages.ResetSkeletonEffectData(target, resetAnimations: false),
                out _,
                out var noAnimations));
            Assert.False(noAnimations);
        }

        [Fact]
        public void ResetSkeletonTypeDataRequiresExactlySeventeenBytes()
        {
            Assert.False(SimMessages.TryReadResetSkeletonEffectData(new byte[16], out _, out _));
            Assert.False(SimMessages.TryReadResetSkeletonEffectData(new byte[18], out _, out _));
        }

        [Fact]
        public void PointAtTypeDataRequiresExactlyFiftySevenBytes()
        {
            Assert.False(SimMessages.TryReadPointAtEffectData(new byte[56], out _, out _, out _, out _, out _, out _));
            Assert.False(SimMessages.TryReadPointAtEffectData(new byte[58], out _, out _, out _, out _, out _, out _));
        }
    }
}

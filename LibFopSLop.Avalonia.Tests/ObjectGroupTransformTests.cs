using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// Pins the multi-root Edit-window delta model: one field change becomes a shared world-space
    /// position/rotation/scale delta applied to every selected root.
    /// </summary>
    public sealed class ObjectGroupTransformTests
    {
        [Fact]
        public void PositionDeltaMovesEveryRootTogether()
        {
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                new Vector3(10, 20, 30),
                Quaternion.Identity,
                Vector3.One,
                new Vector3(12, 22, 33),
                Quaternion.Identity,
                Vector3.One,
                out var delta,
                out var error), error);

            Assert.True(ObjectGroupTransform.TryApply(
                new Vector3(1, 2, 3),
                Quaternion.Identity,
                Vector3.One,
                delta,
                out var position,
                out var rotation,
                out var scale,
                out error), error);

            Assert.Equal(new Vector3(3, 4, 6), position);
            Assert.Equal(Quaternion.Identity, rotation);
            Assert.Equal(Vector3.One, scale);
        }

        [Fact]
        public void RotationDeltaIsAppliedAfterEachRootsOwnRotation()
        {
            var anchorRotation = Quaternion.Identity;
            var requestedRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                anchorRotation,
                Vector3.One,
                Vector3.Zero,
                requestedRotation,
                Vector3.One,
                out var delta,
                out var error), error);

            var rootRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            Assert.True(ObjectGroupTransform.TryApply(
                Vector3.Zero,
                rootRotation,
                Vector3.One,
                delta,
                out _,
                out var targetRotation,
                out _,
                out error), error);

            var sample = Vector3.Normalize(new Vector3(0.4f, -0.7f, 0.3f));
            var expected = Vector3.Transform(Vector3.Transform(sample, rootRotation), requestedRotation);
            var actual = Vector3.Transform(sample, targetRotation);
            Assert.True(
                Vector3.Distance(expected, actual) < 0.0001f,
                $"expected the world delta after the root rotation: expected={expected}, actual={actual}");
        }

        [Fact]
        public void RotationDeltaRoundTripsACompoundRotation()
        {
            var anchor = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.3f, -0.2f, 0.7f));
            var requested = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(-0.5f, 0.9f, 0.1f));
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                anchor,
                Vector3.One,
                Vector3.Zero,
                requested,
                Vector3.One,
                out var delta,
                out var error), error);

            Assert.True(ObjectGroupTransform.TryApply(
                Vector3.Zero,
                anchor,
                Vector3.One,
                delta,
                out _,
                out var result,
                out _,
                out error), error);

            var sample = Vector3.Normalize(new Vector3(0.2f, 0.5f, -0.8f));
            Assert.True(
                Vector3.Distance(Vector3.Transform(sample, requested), Vector3.Transform(sample, result)) < 0.0001f,
                "applying the delta to the anchor must reproduce the requested orientation");
        }

        [Fact]
        public void ScaleFactorIsSharedAcrossRoots()
        {
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(1, 2, 4),
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(2, 1, 2),
                out var delta,
                out var error), error);

            Assert.True(ObjectGroupTransform.TryApply(
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(3, 4, 5),
                delta,
                out _,
                out _,
                out var scale,
                out error), error);

            Assert.Equal(new Vector3(6, 2, 2.5f), scale);
        }

        [Fact]
        public void RegionBoundsAreValidatedPerRoot()
        {
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                new Vector3(250, 10, 10),
                Quaternion.Identity,
                Vector3.One,
                new Vector3(255, 10, 10),
                Quaternion.Identity,
                Vector3.One,
                out var delta,
                out var error), error);

            Assert.False(ObjectGroupTransform.TryApply(
                new Vector3(254, 10, 10),
                Quaternion.Identity,
                Vector3.One,
                delta,
                out _,
                out _,
                out _,
                out error));
            Assert.Contains("outside the region", error);
        }

        [Fact]
        public void ScaleLimitsAreValidatedPerRoot()
        {
            Assert.True(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(2, 2, 2),
                out var delta,
                out var error), error);

            Assert.False(ObjectGroupTransform.TryApply(
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(40, 1, 1),
                delta,
                out _,
                out _,
                out _,
                out error));
            Assert.Contains("outside", error);
        }

        [Fact]
        public void ZeroAnchorScaleIsRejectedInsteadOfProducingInfinity()
        {
            Assert.False(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                Quaternion.Identity,
                new Vector3(1, 0, 1),
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                out _,
                out var error));
            Assert.Contains("zero scale", error);
        }

        [Fact]
        public void NonFiniteAndInvalidRotationsAreRejected()
        {
            Assert.False(ObjectGroupTransform.TryCreateDelta(
                new Vector3(float.NaN, 0, 0),
                Quaternion.Identity,
                Vector3.One,
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                out _,
                out _));
            Assert.False(ObjectGroupTransform.TryCreateDelta(
                Vector3.Zero,
                Quaternion.Zero,
                Vector3.One,
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One,
                out _,
                out var error));
            Assert.Contains("rotation", error);
        }
    }
}

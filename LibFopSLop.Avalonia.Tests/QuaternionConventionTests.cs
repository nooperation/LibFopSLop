using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// Pins the quaternion composition order the constraint solver and the viewer rely on.
    /// LLQuaternion writes <c>a * b</c> for "a first, then b" (row vectors); System.Numerics'
    /// <see cref="Quaternion.Multiply"/> applies its second argument first, so the official
    /// <c>a * b</c> is <c>Multiply(b, a)</c>.
    /// </summary>
    public sealed class QuaternionConventionTests
    {
        [Fact]
        public void QuaternionMultiplyTakesTheRightOperandFirst()
        {
            var v = new Vector3(0.3f, -1f, 0.4f);
            var a = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f);
            var b = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.1f);
            var aThenB = Vector3.Transform(Vector3.Transform(v, a), b);
            var multiplyBA = Vector3.Transform(v, Quaternion.Multiply(b, a));
            Assert.True(
                Vector3.Distance(aThenB, multiplyBA) < 0.0001f,
                $"Multiply(b, a) must be 'a then b': aThenB={aThenB}, multiplyBA={multiplyBA}");
        }

        [Fact]
        public void ComposeRowAppliesTheFirstRotationFirst()
        {
            var currentAt = Vector3.Normalize(new Vector3(0.1f, 0.7f, -0.2f));
            var targetAt = Vector3.Normalize(new Vector3(-0.3f, 0.2f, 0.9f));
            var currentWorld = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f));
            var fixup = SecondLifeConstraintSolver.ShortestArc(currentAt, targetAt);

            // The official computes target_world = cur_rot * fixup_rot: the local child direction
            // is rotated into world space by cur, then the fixup aims that world direction at the
            // target.
            var composed = SecondLifeConstraintSolver.ComposeRow(currentWorld, fixup);
            var local = Vector3.Transform(currentAt, Quaternion.Inverse(currentWorld));
            Assert.True(
                Vector3.Distance(Vector3.Transform(local, composed), targetAt) < 0.0005f,
                "ComposeRow(cur, fixup) must rotate the local direction onto the target");
            Assert.True(
                Vector3.Distance(Vector3.Transform(local, composed), Vector3.Transform(currentAt, fixup)) < 0.0001f,
                "ComposeRow(cur, fixup) must apply cur first, then fixup");
        }
    }
}

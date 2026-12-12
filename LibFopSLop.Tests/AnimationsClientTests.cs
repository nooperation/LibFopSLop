using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class AnimationsClientTests
    {
        private static AvatarAnimationSignal Signal(string id)
        {
            return new AvatarAnimationSignal(Guid.Parse(id), 1, null);
        }

        [Fact]
        public void SignaledSetsSuppressTheDerivedBaseAnimation()
        {
            // Only an empty state falls back to the locally selected stand/walk/run base.
            Assert.True(AnimationsClient.NeedsBaseAnimation([]));

            // AvatarAnimation is a full state and modern sims include a base asset in it; the official
            // viewer plays exactly that set, so a signaled overlay is not a reason to synthesize another.
            var hello = Signal("9b29cd61-c45b-5689-ded2-91756b8d76a9");
            Assert.False(AnimationsClient.NeedsBaseAnimation([hello]));

            // The known built-in locomotion ids are recognized even though the rule no longer needs them.
            Assert.True(AnimationsClient.IsLocomotionAnimation(AnimationsClient.WalkAnimationId));
            Assert.True(AnimationsClient.IsLocomotionAnimation(AnimationsClient.StandAnimationId));
            Assert.True(AnimationsClient.IsLocomotionAnimation(AnimationsClient.RunAnimationId));
            Assert.False(AnimationsClient.IsLocomotionAnimation(Guid.NewGuid()));

            Assert.False(AnimationsClient.NeedsBaseAnimation([Signal("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f")]));
            Assert.False(AnimationsClient.NeedsBaseAnimation([hello, Signal("6ed24bd8-91aa-4b12-ccc7-c97c857ab4e0")]));
        }
    }
}

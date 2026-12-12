using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    /// <summary>
    /// An animated object's signaled animation map follows LLVOAvatar::processAnimationStateChanges:
    /// a repeated id with a new sequence restarts that animation, and a motion starts when its asset
    /// is available rather than when the signal arrived.
    /// </summary>
    public sealed class AnimeshPlaybackStateTests
    {
        private static readonly Guid Tail = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid Ear = Guid.Parse("22222222-2222-2222-2222-222222222222");

        [Fact]
        public void AChangedSequenceRestartsOnlyThatLoadedAnimation()
        {
            var sequences = new Dictionary<Guid, int>();
            var started = new Dictionary<Guid, long>();
            var loaded = new Dictionary<Guid, SecondLifeAnimation>();
            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 1), (Ear, 1)), now: 100));
            AnimeshPlaybackState.MarkLoaded(sequences, started, loaded, Tail, Animation(), now: 110);
            AnimeshPlaybackState.MarkLoaded(sequences, started, loaded, Ear, Animation(), now: 120);

            // A duplicate state (same sequences) does not restart anything.
            Assert.False(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 1), (Ear, 1)), now: 200));
            Assert.Equal(110, started[Tail]);
            Assert.Equal(120, started[Ear]);

            // The tail replay bumps only the tail's sequence; only it restarts, and because the
            // skinned object set did not change the caller must not rebuild structure for it.
            Assert.False(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 2), (Ear, 1)), now: 300));
            Assert.Equal(300, started[Tail]);
            Assert.Equal(120, started[Ear]);
        }

        [Fact]
        public void ANewAnimationStartsWhenItsAssetArrivesNotWhenSignaled()
        {
            var sequences = new Dictionary<Guid, int>();
            var started = new Dictionary<Guid, long>();
            var loaded = new Dictionary<Guid, SecondLifeAnimation>();

            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 7)), now: 100));
            Assert.False(started.ContainsKey(Tail));

            AnimeshPlaybackState.MarkLoaded(sequences, started, loaded, Tail, Animation(), now: 250);
            Assert.Equal(250, started[Tail]);
            Assert.True(loaded.ContainsKey(Tail));

            // The same signal arriving after the download must not restart the animation.
            Assert.False(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 7)), now: 300));
            Assert.Equal(250, started[Tail]);
        }

        [Fact]
        public void StoppingAnAnimationDropsItsAssetAndClock()
        {
            var sequences = new Dictionary<Guid, int>();
            var started = new Dictionary<Guid, long>();
            var loaded = new Dictionary<Guid, SecondLifeAnimation>();
            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 1)), now: 100));
            AnimeshPlaybackState.MarkLoaded(sequences, started, loaded, Tail, Animation(), now: 100);

            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled(), now: 200));
            Assert.Empty(sequences);
            Assert.Empty(started);
            Assert.Empty(loaded);
        }

        [Fact]
        public void AnAssetThatArrivesAfterItsAnimationStoppedIsDiscarded()
        {
            var sequences = new Dictionary<Guid, int>();
            var started = new Dictionary<Guid, long>();
            var loaded = new Dictionary<Guid, SecondLifeAnimation>();
            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled((Tail, 1)), now: 100));
            Assert.True(AnimeshPlaybackState.Apply(sequences, started, loaded, Signaled(), now: 110));

            AnimeshPlaybackState.MarkLoaded(sequences, started, loaded, Tail, Animation(), now: 120);
            Assert.Empty(loaded);
            Assert.Empty(started);
        }

        private static Dictionary<Guid, int> Signaled(params (Guid Id, int Sequence)[] entries)
        {
            return entries.ToDictionary(entry => entry.Id, entry => entry.Sequence);
        }

        // The state machine only needs dictionary identity; the animation payload is irrelevant.
        private static SecondLifeAnimation Animation() => null!;
    }
}

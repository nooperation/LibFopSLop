using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldPerformanceTunerTests
    {
        private static WorldTunerFrame Frame(double frameMs, double avatarTotal = 0, double avatarMax = 0, float drawDistance = 128, int tuned = 0, int nearby = 0) =>
            new(frameMs, false, avatarTotal, avatarMax, drawDistance, tuned, nearby, 60);

        [Fact]
        public void EnablingWithAnUnlimitedCapSeedsItJustUnderTheMaximum()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true };
            Assert.Equal(WorldPerformanceTuner.ArtUnlimitedNanoseconds - 1_000, tuner.ArtCapNanoseconds);
        }

        [Fact]
        public void SceneBoundFramesStepTheDrawDistanceDownAndThenWait()
        {
            // 100 ms frames with little avatar time: the scene alone misses a 15 FPS target.
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15 };
            float drawDistance = 128;
            var changes = new List<(int Frame, float Distance)>();
            for (var frame = 0; frame < 400; frame++)
            {
                var result = tuner.Update(Frame(100, avatarTotal: 1, avatarMax: 0.5, drawDistance: drawDistance));
                if (result.DrawDistance is { } next)
                {
                    drawDistance = next;
                    changes.Add((frame, next));
                }
            }

            Assert.True(changes.Count >= 2);
            Assert.Equal(118, changes[0].Distance);
            Assert.Equal(108, changes[1].Distance);
            // At most one scene change per max(fps, 50) frames.
            Assert.True(changes[1].Frame - changes[0].Frame > 50);
        }

        [Fact]
        public void AtTheMinimumDrawDistanceTheCapDropsBelowTheSlowestAvatar()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15 };
            WorldTunerChanges result = default;
            for (var frame = 0; frame < 200 && result.ArtCapChanged == false; frame++)
            {
                result = tuner.Update(Frame(100, avatarTotal: 4, avatarMax: 2, drawDistance: 32));
            }

            Assert.True(result.ArtCapChanged);
            Assert.Equal(2_000_000 - WorldPerformanceTuner.ArtMinimumAdjustDownNanoseconds, tuner.ArtCapNanoseconds);
            Assert.True(WorldPerformanceTuner.ExceedsCap(2, tuner.ArtCapNanoseconds));
            Assert.False(WorldPerformanceTuner.ExceedsCap(1.5, tuner.ArtCapNanoseconds));
        }

        [Fact]
        public void AvatarBoundFramesLowerTheCapWithoutTouchingTheDrawDistance()
        {
            // 80 ms frames, 60 ms of avatars: the scene alone (20 ms) meets 15 FPS, so only avatars are tuned.
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15 };
            var capChanges = 0;
            for (var frame = 0; frame < 20; frame++)
            {
                var result = tuner.Update(Frame(80, avatarTotal: 60, avatarMax: 8, drawDistance: 128));
                Assert.Null(result.DrawDistance);
                capChanges += result.ArtCapChanged ? 1 : 0;
            }

            Assert.True(capChanges > 0);
            Assert.True(tuner.ArtCapNanoseconds < 8_000_000);
            Assert.True(tuner.ArtCapNanoseconds >= WorldPerformanceTuner.ArtMinimumNanoseconds);
        }

        [Fact]
        public void SceneOnlyNeverTouchesTheCap()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15, Strategy = WorldTuningStrategy.SceneOnly };
            var cap = tuner.ArtCapNanoseconds;
            for (var frame = 0; frame < 300; frame++)
            {
                tuner.Update(Frame(80, avatarTotal: 60, avatarMax: 8, drawDistance: 32));
            }

            Assert.Equal(cap, tuner.ArtCapNanoseconds);
        }

        [Fact]
        public void StableAboveTheTargetRaisesTheCapAndTurnsTuningOff()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15, ArtCapNanoseconds = 1_000_000 };
            var disabledAt = -1;
            for (var frame = 0; frame < 1000 && disabledAt < 0; frame++)
            {
                var result = tuner.Update(Frame(20, avatarTotal: 2, avatarMax: 1, drawDistance: 256, tuned: 3));
                if (result.Disabled)
                {
                    disabledAt = frame;
                    Assert.True(result.ArtCapChanged);
                }
            }

            // Three change intervals (3 x 50 frames) after the last change.
            Assert.True(disabledAt >= 150);
            Assert.False(tuner.Enabled);
            Assert.Equal(1_000_000 + WorldPerformanceTuner.ArtMinimumAdjustUpNanoseconds, tuner.ArtCapNanoseconds);
        }

        [Fact]
        public void LockedTuningRaisesTheDrawDistanceBackTowardTheTarget()
        {
            // The restore branch needs frame + cap under the target frame time, so the cap is already tuned down.
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15, Locked = true, ArtCapNanoseconds = 1_000_000 };
            float drawDistance = 64;
            for (var frame = 0; frame < 2000; frame++)
            {
                if (tuner.Update(Frame(20, drawDistance: drawDistance)).DrawDistance is { } next)
                {
                    drawDistance = next;
                }
            }

            Assert.True(tuner.Enabled);
            Assert.True(drawDistance > 64);
            Assert.True(drawDistance <= tuner.TargetDrawDistance);
        }

        [Fact]
        public void ReachingTheTargetByDrawDistanceAloneStillTurnsTuningOff()
        {
            // The cap is still the enable-time seed: no avatar was demoted.
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 50 };
            var disabled = false;
            for (var frame = 0; frame < 1000 && disabled == false; frame++)
            {
                disabled = tuner.Update(Frame(16.8, avatarTotal: 1, avatarMax: 0.5, drawDistance: 32)).Disabled;
            }

            Assert.True(disabled);
        }

        [Fact]
        public void SleptFramesHoldTuningForFiveSecondsOfTargetFrames()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true, TargetFps = 15 };
            tuner.Update(new WorldTunerFrame(250, true, 0, 0, 128, 0, 0, 60));
            for (var frame = 0; frame < 15 * 5; frame++)
            {
                Assert.False(tuner.Update(Frame(100, avatarTotal: 4, avatarMax: 2, drawDistance: 32)).Any);
            }
        }

        [Fact]
        public void ImpostorByDistanceFollowsTheNearbyCount()
        {
            var tuner = new WorldPerformanceTuner { Enabled = true, ImpostorByDistance = true };
            Assert.Equal(5, tuner.Update(Frame(16, nearby: 5)).NonImpostors);
            Assert.Null(tuner.Update(Frame(16, nearby: 5)).NonImpostors);
            Assert.Equal(0, tuner.Update(Frame(16, nearby: 80)).NonImpostors);
        }
    }
}

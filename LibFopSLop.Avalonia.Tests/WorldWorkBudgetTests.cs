using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldWorkBudgetTests
    {
        [Fact]
        public async Task GrantsSlotsInPriorityOrderAndTransfersOnRelease()
        {
            var budget = new WorldWorkBudgetCore(1);
            var first = await budget.AcquireAsync(WorldWorkPriority.Normal);
            Assert.Equal(1, budget.InUse);

            var order = new List<string>();
            var low = budget.AcquireAsync(WorldWorkPriority.Low).AsTask().ContinueWith(task =>
            {
                lock (order)
                {
                    order.Add("low");
                }

                task.Result.Dispose();
            }, TaskScheduler.Default);
            var normal = budget.AcquireAsync(WorldWorkPriority.Normal).AsTask().ContinueWith(task =>
            {
                lock (order)
                {
                    order.Add("normal");
                }

                task.Result.Dispose();
            }, TaskScheduler.Default);
            var high = budget.AcquireAsync(WorldWorkPriority.High).AsTask().ContinueWith(task =>
            {
                lock (order)
                {
                    order.Add("high");
                }

                task.Result.Dispose();
            }, TaskScheduler.Default);

            Assert.True(SpinWait.SpinUntil(() => budget.Waiting == 3, TimeSpan.FromSeconds(2)));
            first.Dispose();
            await Task.WhenAll(low, normal, high);
            Assert.Equal(["high", "normal", "low"], order);
            Assert.Equal(0, budget.InUse);
        }

        [Fact]
        public async Task CancelledWaiterDoesNotConsumeSlot()
        {
            var budget = new WorldWorkBudgetCore(1);
            using var held = await budget.AcquireAsync(WorldWorkPriority.Normal);
            using var cancellation = new CancellationTokenSource();
            var waiting = budget.AcquireAsync(WorldWorkPriority.High, cancellation.Token);
            Assert.True(SpinWait.SpinUntil(() => budget.Waiting == 1, TimeSpan.FromSeconds(2)));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await waiting);
            Assert.Equal(0, budget.Waiting);
        }

        [Fact]
        public async Task RunAsyncReleasesSlotWhenWorkCompletes()
        {
            var budget = new WorldWorkBudgetCore(2);
            var value = await budget.RunAsync(
                WorldWorkPriority.Normal,
                CancellationToken.None,
                () => 42);
            Assert.Equal(42, value);
            Assert.Equal(0, budget.InUse);
        }

        [Fact]
        public void SharedBudgetExposesPositiveCapacity()
        {
            Assert.True(WorldWorkBudget.Capacity >= 1);
            Assert.True(WorldWorkBudget.Capacity <= WorldWorkBudget.MaximumCapacity);
        }

        [Fact]
        public void TryAcquireOnlySucceedsWhileSlotsAreFree()
        {
            var budget = new WorldWorkBudgetCore(1);
            Assert.True(budget.TryAcquire(out var held));
            Assert.Equal(1, budget.InUse);
            Assert.False(budget.TryAcquire(out _));
            held.Dispose();
            Assert.Equal(0, budget.InUse);
            Assert.True(budget.TryAcquire(out var again));
            again.Dispose();
            Assert.Equal(0, budget.InUse);
        }

        [Fact]
        public void RunIndexedExecutesEveryItemExactlyOnce()
        {
            const int itemCount = 128;
            var visits = new int[itemCount];
            WorldWorkBudget.RunIndexed(
                itemCount,
                index => Interlocked.Increment(ref visits[index]),
                maximumHelpers: 3);

            Assert.All(visits, visit => Assert.Equal(1, visit));
        }

        [Theory]
        [InlineData("off", true, WorldWorkPacingMode.Off)]
        [InlineData("0", true, WorldWorkPacingMode.Off)]
        [InlineData("false", true, WorldWorkPacingMode.Off)]
        [InlineData(" Sleep ", true, WorldWorkPacingMode.Sleep)]
        [InlineData("frame", true, WorldWorkPacingMode.Frame)]
        [InlineData("true", true, WorldWorkPacingMode.Frame)]
        [InlineData("fast", false, WorldWorkBudget.DefaultPacingMode)]
        [InlineData(null, false, WorldWorkBudget.DefaultPacingMode)]
        public void PacingModeNamesAreParsed(string? value, bool known, WorldWorkPacingMode expected)
        {
            Assert.Equal(known, WorldWorkBudget.TryParsePacingMode(value, out var mode));
            Assert.Equal(expected, mode);
        }

        [Fact]
        public void PacingOverrideReadsAModeThenBurstAndRest()
        {
            var burst = WorldWorkBudget.PaceBurstMilliseconds;
            var rest = WorldWorkBudget.PaceRestMilliseconds;
            try
            {
                Assert.Equal(WorldWorkBudget.DefaultPacingMode, WorldWorkBudget.ApplyPacingOverride(null));
                Assert.Equal(WorldWorkBudget.DefaultPacingMode, WorldWorkBudget.ApplyPacingOverride("  "));
                Assert.Equal(WorldWorkPacingMode.Off, WorldWorkBudget.ApplyPacingOverride("0"));
                Assert.Equal(burst, WorldWorkBudget.PaceBurstMilliseconds, 3);

                Assert.Equal(WorldWorkPacingMode.Sleep, WorldWorkBudget.ApplyPacingOverride("sleep, 8, 2.5"));
                Assert.Equal(8, WorldWorkBudget.PaceBurstMilliseconds, 3);
                Assert.Equal(2.5, WorldWorkBudget.PaceRestMilliseconds, 3);

                // Numbers alone keep the default mode.
                Assert.Equal(WorldWorkBudget.DefaultPacingMode, WorldWorkBudget.ApplyPacingOverride("6"));
                Assert.Equal(6, WorldWorkBudget.PaceBurstMilliseconds, 3);
                Assert.Equal(2.5, WorldWorkBudget.PaceRestMilliseconds, 3);
            }
            finally
            {
                WorldWorkBudget.PaceBurstMilliseconds = burst;
                WorldWorkBudget.PaceRestMilliseconds = rest;
            }
        }

        [Theory]
        // now, frame start, period, margin, minimum -> end. Times in ticks of any unit.
        [InlineData(1_040, 1_000, 166, 20, 10, 1_146)]   // 4 ms into a 16.6 ms frame: work until 2 ms before the next
        [InlineData(1_150, 1_000, 166, 20, 10, 1_160)]   // inside the margin: the minimum window
        [InlineData(1_200, 1_000, 166, 20, 10, 1_312)]   // the frame overran its period: aim at the period after
        [InlineData(1_000, 1_000, 166, 20, 10, 1_146)]
        [InlineData(1_000, 400, 0, 20, 10, 1_010)]       // no period known: the minimum
        public void AFrameWindowEndsShortlyBeforeTheNextFrameIsDue(long now, long frameStart, long period, long margin, long minimum, long expected)
        {
            Assert.Equal(expected, WorldWorkBudget.SelectFrameWindowEnd(now, frameStart, period, margin, minimum));
        }

        [Fact]
        public void ARestIsLongerAfterALateFrame()
        {
            Assert.Equal(400, WorldWorkBudget.SelectPaceRestTicks(400, frameWasLate: false));
            Assert.Equal(400 * WorldWorkBudget.PaceLateFrameRestFactor, WorldWorkBudget.SelectPaceRestTicks(400, frameWasLate: true));
        }

        [Fact]
        public async Task ALoweredCapacityHoldsWhileWorkIsQueued()
        {
            var budget = new WorldWorkBudgetCore(2);
            var first = await budget.AcquireAsync(WorldWorkPriority.Normal);
            var second = await budget.AcquireAsync(WorldWorkPriority.Normal);
            var third = budget.AcquireAsync(WorldWorkPriority.Normal);
            budget.SetCapacity(1);

            // The slot over the new capacity is given up, not handed to the waiter.
            first.Dispose();
            Assert.Equal(1, budget.InUse);
            Assert.False(third.IsCompleted);

            second.Dispose();
            using var lease = await third;
            Assert.Equal(1, budget.InUse);
        }

        [Fact]
        public async Task AnOriginCountsItsWaitingGrantedAndCancelledRequests()
        {
            var budget = new WorldWorkBudgetCore(1);
            var origin = WorldWorkOrigin.For("C:\\src\\OriginCensusTest.cs", 12);
            Assert.Equal("OriginCensusTest:12", origin.Name);
            Assert.Same(origin, WorldWorkOrigin.For("C:\\src\\OriginCensusTest.cs", 12));

            // A free slot is granted without queueing.
            var first = await budget.AcquireAsync(WorldWorkPriority.Normal, default, origin);
            Assert.Equal((0, 1L, 0L), (origin.Waiting, origin.Granted, origin.Canceled));

            using var cancel = new CancellationTokenSource();
            var second = budget.AcquireAsync(WorldWorkPriority.Normal, default, origin);
            var third = budget.AcquireAsync(WorldWorkPriority.Normal, cancel.Token, origin);
            Assert.Equal(2, origin.Waiting);

            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await third);
            Assert.Equal((1, 1L, 1L), (origin.Waiting, origin.Granted, origin.Canceled));

            first.Dispose();
            using var lease = await second;
            Assert.Equal((0, 2L, 1L), (origin.Waiting, origin.Granted, origin.Canceled));
        }

        [Fact]
        public void CheckpointOutsidePacedWorkReturnsAtOnce()
        {
            // The UI thread, dedicated threads and jobs on machines with more processors never entered paced work.
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var index = 0; index < 1000; index++)
            {
                WorldWorkBudget.Checkpoint();
            }

            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds < 50);
        }

        [Fact]
        public void RunIndexedRethrowsBodyFailure()
        {
            Assert.Throws<InvalidOperationException>(() => WorldWorkBudget.RunIndexed(
                64,
                index =>
                {
                    if (index == 5)
                    {
                        throw new InvalidOperationException("item failed");
                    }
                },
                maximumHelpers: 3));
        }
    }
}

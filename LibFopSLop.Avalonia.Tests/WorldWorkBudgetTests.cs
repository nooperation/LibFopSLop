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
    }
}

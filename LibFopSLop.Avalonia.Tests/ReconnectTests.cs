using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ReconnectTests
    {
        [Fact]
        public void TheWaitsGrowAndEnd()
        {
            var waits = Enumerable.Range(1, 20).Select(MainViewModel.ReconnectDelay).TakeWhile(delay => delay is not null).Select(delay => delay!.Value).ToList();
            Assert.Equal(10, waits.Count);
            Assert.Equal(waits.Order(), waits);
            Assert.True(waits[0] >= TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void OnlyAFailureThatCanPassIsTriedAgain()
        {
            Assert.True(MainViewModel.MayReconnectAfter(new TimeoutException()));
            Assert.False(MainViewModel.MayReconnectAfter(new OperationCanceledException()));
        }
    }
}

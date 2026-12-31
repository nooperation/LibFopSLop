using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MeshUploadBuffersTests
{
    private sealed class Clock : TimeProvider
    {
        public long Now { get; set; } = 1;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void ABufferIsUsedAgainUntilNothingWasTakenForAWhile()
    {
        var clock = new Clock();
        var buffers = new MeshUploadBuffers(clock);
        var first = buffers.Rent(100_000);
        Assert.True(first.Length >= 100_000);
        buffers.Return(first);

        clock.Now += MeshUploadBuffers.IdleMilliseconds - 1;
        buffers.TidyIdle();
        Assert.Same(first, buffers.Rent(100_000));
        buffers.Return(first);

        clock.Now += MeshUploadBuffers.IdleMilliseconds;
        buffers.TidyIdle();
        Assert.NotSame(first, buffers.Rent(100_000));
    }

    [Fact]
    public void ABufferFromBeforeTheDropCanStillBeReturned()
    {
        var clock = new Clock();
        var buffers = new MeshUploadBuffers(clock);
        var early = buffers.Rent(100_000);
        clock.Now += MeshUploadBuffers.IdleMilliseconds;
        buffers.TidyIdle();
        buffers.Return(early);
        Assert.Equal(early.Length, buffers.Rent(100_000).Length);
    }

    [Fact]
    public void MemoryPressureDropsThem()
    {
        var buffers = new MeshUploadBuffers(new Clock());
        var first = buffers.Rent(100_000);
        buffers.Return(first);
        buffers.Trim(MemoryPressure.Normal);
        Assert.Same(first, buffers.Rent(100_000));
        buffers.Return(first);
        buffers.Trim(MemoryPressure.Elevated);
        Assert.NotSame(first, buffers.Rent(100_000));
    }
}

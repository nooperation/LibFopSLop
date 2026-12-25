using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class HeldMessagesTests
{
    [Fact]
    public void ASenderGetsTheirMessagesBackOnce()
    {
        var held = new HeldMessages<string>();
        var ann = Guid.NewGuid();
        Assert.True(held.TryAdd(ann, "one", out _));
        Assert.True(held.TryAdd(ann, "two", out _));
        Assert.True(held.TryAdd(Guid.NewGuid(), "other", out _));
        Assert.Equal(2, held.Count(ann));
        Assert.Equal(["one", "two"], held.Take(ann));
        Assert.Empty(held.Take(ann));
    }

    [Fact]
    public void WhatFindsNoRoomIsToldOncePerSender()
    {
        var held = new HeldMessages<int>();
        var ann = Guid.NewGuid();
        for (var index = 0; index < HeldMessages<int>.MostPerSender; index++)
        {
            Assert.True(held.TryAdd(ann, index, out var lost));
            Assert.False(lost);
        }

        Assert.False(held.TryAdd(ann, 50, out var isFirst));
        Assert.True(isFirst);
        Assert.False(held.TryAdd(ann, 51, out isFirst));
        Assert.False(isFirst);
        Assert.Equal(HeldMessages<int>.MostPerSender, held.Take(ann).Count);
        Assert.True(held.TryAdd(ann, 52, out _));
    }

    [Fact]
    public void ThereIsRoomForACertainNumberOfSenders()
    {
        var held = new HeldMessages<int>();
        for (var index = 0; index < HeldMessages<int>.MostSenders; index++)
        {
            Assert.True(held.TryAdd(Guid.NewGuid(), index, out _));
        }

        Assert.False(held.TryAdd(Guid.NewGuid(), 1, out var isFirst));
        Assert.True(isFirst);
    }
}

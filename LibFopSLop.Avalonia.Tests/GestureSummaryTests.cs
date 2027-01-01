using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class GestureSummaryTests
    {
        [Fact]
        public void WhatIsSaidAloudComesFirst()
        {
            Assert.Equal("Says “Beep!” · Moves · Plays a sound", GestureSummary.Of([new GestureAnimationStep("a", Guid.NewGuid()), new GestureSoundStep("s", Guid.NewGuid()), new GestureChatStep("Beep!")]));
            Assert.Equal("Says “one” and more", GestureSummary.Of([new GestureChatStep("one"), new GestureChatStep("two")]));
            Assert.Equal("Says “/me waves”", GestureSummary.Of([new GestureChatStep("/me waves")]));
        }

        [Fact]
        public void LinesForObjectsAreNotSaid()
        {
            Assert.Equal("Tells an object what to do", GestureSummary.Of([new GestureChatStep("/934 lear|0.1")]));
            Assert.Equal("Moves", GestureSummary.Of([new GestureChatStep("/-5 open"), new GestureAnimationStep("a", Guid.NewGuid())]));
        }

        [Fact]
        public void StoppingAnAnimationIsNoMovement()
        {
            Assert.Equal(string.Empty, GestureSummary.Of([new GestureAnimationStep("a", Guid.NewGuid(), GestureClient.AnimFlagStop), new GestureWaitStep(1)]));
        }
    }
}

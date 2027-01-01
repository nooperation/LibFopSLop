using Avalonia.Automation;
using LibFopSLop.Avalonia.Services;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WindowSpeechTests
    {
        [Fact]
        public void WithoutOtherWindowsTheStatusBarSaysItAtOnce()
        {
            using var announcer = new AnnouncementService(new ViewerSettings());
            announcer.Announce("Saved.");
            Assert.StartsWith("Saved.", announcer.LiveText);
        }

        [Theory]
        [InlineData(WindowSpeech.None, true)]
        [InlineData(WindowSpeech.Said, true)]
        [InlineData(WindowSpeech.SaidByItsStatusLine, false)]
        public void WhatAStatusLineSaysIsNotPutInTheStatusBarToo(WindowSpeech speech, bool isShown)
        {
            using var announcer = new AnnouncementService(new ViewerSettings()) { SayInWindow = (_, _) => speech, Later = static action => action() };
            announcer.Announce("Saved.");
            Assert.Equal(isShown, announcer.LiveText.StartsWith("Saved.", StringComparison.Ordinal));
        }

        [Fact]
        public void LinesSaidTogetherAreSentences()
        {
            Assert.Equal("Paid L$3. Nobody yet. Loading…", LiveRegions.Sentences(["Paid L$3", "Nobody yet.", "Loading…"]));
        }

        [Fact]
        public void TheStatusBarIsSilentWhileAnotherWindowIsInUse()
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(AutomationLiveSetting.Off, WindowVoice.PoliteHere.Convert(true, typeof(AutomationLiveSetting), null, culture));
            Assert.Equal(AutomationLiveSetting.Polite, WindowVoice.PoliteHere.Convert(false, typeof(AutomationLiveSetting), null, culture));
            Assert.Equal(AutomationLiveSetting.Assertive, WindowVoice.AssertiveHere.Convert(false, typeof(AutomationLiveSetting), null, culture));
        }
    }
}

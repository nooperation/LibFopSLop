using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ReadingAloudTests
{
    [Theory]
    [InlineData("Ann: hello, how are you?", "Ann: hello, how are you?")]
    [InlineData("Ann: see https://www.example.com/a/b?c=d&e=5#x.", "Ann: see link to example.com.")]
    [InlineData("Ann: (www.example.org/x)", "Ann: (link to example.org)")]
    [InlineData("Ann: [https://example.com/x my shop] is open", "Ann: my shop, link to example.com is open")]
    [InlineData("Ann: http://maps.secondlife.com/secondlife/Sandbox%20Island/128/128/25", "Ann: place in Sandbox Island")]
    [InlineData("Ann: secondlife://Dore/1/2/3 now", "Ann: place in Dore now")]
    [InlineData("Ann: secondlife:///app/agent/0e346d8b-4433-4d66-a6b0-fd37083abc4c/about", "Ann: Second Life link")]
    [InlineData("Ann: noooooooo!!!!!!!", "Ann: nooo!")]
    [InlineData("Ann: wait..... what", "Ann: wait. what")]
    [InlineData("Ann: *~*~* welcome *~*~*", "Ann: welcome")]
    [InlineData("Ann: ░▒▓█▓▒░", "Ann: a drawing")]
    [InlineData("Ann: as follows:", "Ann: as follows:")]
    [InlineData("Ann: 1000000 L$ :-)", "Ann: 1000000 L$ :-)")]
    [InlineData("Ann: http://", "Ann: http://")]
    public void LinesAreReadAsAPersonWouldReadThem(string line, string spoken)
    {
        Assert.Equal(spoken, SpokenText.For(line));
    }

    [Fact]
    public void LongTextsEndAtAWord()
    {
        var spoken = SpokenText.For(string.Join(' ', Enumerable.Repeat("words", 200)));
        Assert.EndsWith("words, and so on", spoken);
        Assert.InRange(spoken.Length, SpokenText.MaximumLength - 10, SpokenText.MaximumLength + 12);
        Assert.InRange(SpokenText.For(new string('字', 20_000)).Length, 1, 10);
    }

    [Fact]
    public void TheOldestLinesAreLeftOutWhenTheVoiceFallsBehind()
    {
        var queue = new SpeechQueue();
        for (var index = 1; index <= 10; index++)
        {
            queue.Add(index.ToString("D2") + new string('a', 48), isUrgent: false);
        }

        // 20 seconds are 300 characters
        Assert.Equal((6, 4L), (queue.Count, queue.LeftOutTotal));
        Assert.Equal("4 lines left out.", queue.Next());
        Assert.StartsWith("05", queue.Next());
        Assert.StartsWith("06", queue.Next());

        // A fast voice gets through more
        queue.Rate = 10;
        for (var index = 11; index <= 20; index++)
        {
            queue.Add(index.ToString("D2") + new string('a', 48), isUrgent: false);
        }

        Assert.Equal((14, 4L), (queue.Count, queue.LeftOutTotal));
    }

    [Fact]
    public void UrgentLinesGoFirstAndAreNeverLeftOut()
    {
        var queue = new SpeechQueue();
        queue.Add("chat", isUrgent: false);
        queue.Add("restart in a minute", isUrgent: true);
        queue.Add("signed out", isUrgent: true);
        queue.Add(new string('a', 1000), isUrgent: false);
        Assert.Equal("restart in a minute", queue.Next());
        Assert.Equal("signed out", queue.Next());
        Assert.Equal("1 line left out.", queue.Next());
        Assert.Equal(1000, queue.Next()!.Length);
        Assert.Null(queue.Next());

        queue.Add("chat", isUrgent: false);
        queue.Clear();
        Assert.Null(queue.Next());
    }
}

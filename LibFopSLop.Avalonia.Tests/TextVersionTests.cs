using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class TextVersionTests : IDisposable
{
    private static readonly DateTime s_time = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "fopslop-versions-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _item = Guid.NewGuid();

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void TheTextBeforeTheFirstSaveIsKeptToo()
    {
        var store = new TextVersionStore(_directory);

        Assert.True(store.Keep(_item, Guid.Empty, "one", "two", s_time));
        Assert.True(store.Keep(_item, Guid.Empty, "two", "three", s_time.AddMinutes(1)));

        var versions = store.List(_item, Guid.Empty);
        Assert.Equal(["three", "two", "one"], versions.Select(store.Read));
        Assert.Equal([true, true, false], versions.Select(static version => version.WasSaved));
        Assert.Equal(s_time.AddMinutes(1), versions[0].KeptUtc);
        Assert.Empty(store.List(_item, Guid.NewGuid()));
    }

    [Fact]
    public void ATextChangedElsewhereIsKeptAndAnUnchangedOneIsNot()
    {
        var store = new TextVersionStore(_directory);
        store.Keep(_item, Guid.Empty, string.Empty, "mine", s_time);
        store.Keep(_item, Guid.Empty, "mine", "mine", s_time.AddMinutes(1));
        Assert.Single(store.List(_item, Guid.Empty));

        store.Keep(_item, Guid.Empty, "changed in another viewer", "mine again", s_time.AddMinutes(2));

        Assert.Equal(["mine again", "changed in another viewer", "mine"], store.List(_item, Guid.Empty).Select(store.Read));
    }

    [Fact]
    public void AClockSetBackKeepsTheOrder()
    {
        var store = new TextVersionStore(_directory);
        store.Keep(_item, Guid.Empty, null, "first", s_time);
        store.Keep(_item, Guid.Empty, "first", "second", s_time.AddHours(-1));

        Assert.Equal(["second", "first"], store.List(_item, Guid.Empty).Select(store.Read));
    }

    [Fact]
    public void OnlyTheLastOnesAreKept()
    {
        var store = new TextVersionStore(_directory);
        for (var save = 0; save < TextVersionStore.MostVersions + 5; save++)
        {
            store.Keep(_item, Guid.Empty, null, $"text {save}", s_time.AddMinutes(save));
        }

        var versions = store.List(_item, Guid.Empty);
        Assert.Equal(TextVersionStore.MostVersions, versions.Count);
        Assert.Equal($"text {TextVersionStore.MostVersions + 4}", store.Read(versions[0]));
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("", "a", "+a")]
    [InlineData("a\nb\nc", "a\nx\nc", " a -b +x  c")]
    [InlineData("a\nb\nc\nd", "b\nc\ne\nd", "-a  b  c +e  d")]
    [InlineData("a\r\nb", "a\nb", " a  b")]
    public void LinesAreCompared(string before, string after, string expected)
    {
        var marks = TextComparison.Compare(before, after).Select(static line => (line.Change switch { LineChange.Added => "+", LineChange.Removed => "-", _ => " " }) + line.Text);
        Assert.Equal(expected, string.Join(" ", marks));
    }

    [Fact]
    public void NumbersBelongToTheirOwnText()
    {
        var lines = TextComparison.Compare("a\nb\nc", "a\nc\nd");

        Assert.Equal(new ComparedLine(LineChange.Removed, 2, 0, "b"), lines[1]);
        Assert.Equal(new ComparedLine(LineChange.Same, 3, 2, "c"), lines[2]);
        Assert.Equal(new ComparedLine(LineChange.Added, 0, 3, "d"), lines[3]);
    }

    [Fact]
    public void LinesFarFromAChangeAreFolded()
    {
        var before = string.Join('\n', Enumerable.Range(1, 40).Select(static line => $"line {line}"));
        var folded = TextComparison.Fold(TextComparison.Compare(before, before.Replace("line 20\n", "other\n")));

        Assert.Equal(LineChange.Skipped, folded[0].Change);
        Assert.Equal("16 lines are the same", folded[0].Text);
        Assert.Equal(10, folded.Count);
        Assert.Equal("17 lines are the same", folded[^1].Text);
    }

    [Fact]
    public void VeryLongTextsAreStillCompared()
    {
        var before = string.Join('\n', Enumerable.Range(0, 9000).Select(static line => $"a{line}"));
        var after = string.Join('\n', Enumerable.Range(0, 9000).Select(static line => $"b{line}"));

        Assert.Equal(18000, TextComparison.Compare(before, after).Count);
    }
}

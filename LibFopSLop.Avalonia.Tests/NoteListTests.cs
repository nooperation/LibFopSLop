using System.Text.Json;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NoteListTests : IDisposable
{
    private static readonly DateTimeOffset s_start = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("notes").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void NotesComeBackFromTheFileWithTheNewestFirst()
    {
        var path = Path.Combine(_folder, "account", NoteList.FileName);
        var notes = new NoteList();
        var shop = notes.Add("Shop\nred boots, L$50", new NotePlace("Ahern", 10, 20, 30), s_start);
        notes.Add("Ask about the script", null, s_start.AddMinutes(1));
        Assert.True(notes.IsChanged);
        Assert.True(notes.Change(shop.Id, "Shop\nblue boots", s_start.AddMinutes(2)));
        Assert.False(notes.Change(shop.Id, "Shop\nblue boots", s_start.AddMinutes(3)));
        notes.Save(path);
        Assert.False(notes.IsChanged);

        var again = new NoteList();
        again.Load(path);
        Assert.Equal(notes.Find(null), again.Find(null));
        Assert.Equal("Shop", again.Find(null)[0].Title);
        Assert.Equal(new NotePlace("Ahern", 10, 20, 30), again.InRegion("ahern").Single().Place);
        Assert.True(again.Remove(shop.Id));
        Assert.Empty(again.InRegion("Ahern"));
    }

    [Theory]
    [InlineData("boots red", 1)]
    [InlineData("AHERN", 1)]
    [InlineData("ahern script", 0)]
    [InlineData(" ", 2)]
    public void FindsEveryWordInTheTextOrTheRegion(string search, int expected)
    {
        var notes = new NoteList();
        notes.Add("Red boots", new NotePlace("Ahern", 0, 0, 0), s_start);
        notes.Add("Ask about the script", null, s_start);
        Assert.Equal(expected, notes.Find(search).Count);
    }

    [Fact]
    public void ADamagedFileIsReported()
    {
        var path = Path.Combine(_folder, NoteList.FileName);
        File.WriteAllText(path, "[{");
        Assert.Throws<JsonException>(() => new NoteList().Load(path));
        File.WriteAllText(path, "[null, {\"Text\":null}, {\"Text\":\"a\",\"Place\":{}}, {\"Text\":\"b\"}]");
        var notes = new NoteList();
        notes.Load(path);
        Assert.Equal("b", Assert.Single(notes.Find(null)).Text);
    }

    [Fact]
    public void TheTitleIsTheFirstLineWithText()
    {
        Assert.Equal("Empty note", new Note(Guid.Empty, " \n ", null, s_start).Title);
        Assert.Equal("a", new Note(Guid.Empty, "\r\n  a \r\nb", null, s_start).Title);
        Assert.Equal(80, new Note(Guid.Empty, new string('x', 500), null, s_start).Title.Length);
    }
}

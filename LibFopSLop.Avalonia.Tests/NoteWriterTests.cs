using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NoteWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "libfopslop-notes-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptDraftStore _drafts;

    public NoteWriterTests()
    {
        _drafts = new ScriptDraftStore(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void ANewNoteIsThereAgainUntilItIsGivenUp()
    {
        var note = New();
        Assert.False(note.HasChanges);
        Assert.False(note.WasKept);
        note.Name = "Shopping";
        note.Text = "a hat\n\nand shoes";
        note.Keep();

        var again = New();
        Assert.True(again.WasKept);
        Assert.Equal(("Shopping", "a hat\n\nand shoes"), (again.Name, again.Text));
        again.GiveUp();
        // The page is left after that, which keeps things otherwise
        again.Keep();
        Assert.False(New().WasKept);
    }

    [Fact]
    public async Task ASecondTryDoesNotMakeASecondNotecard()
    {
        var note = New();
        note.Text = "Meet at the café\nat eight";
        var id = Guid.NewGuid();
        var made = new List<string>();
        Task<Guid> Create(string name)
        {
            made.Add(name);
            return Task.FromResult(id);
        }

        await Assert.ThrowsAsync<TimeoutException>(() => note.SaveAsync(Create, static (_, _) => throw new TimeoutException()));
        Assert.Equal(["Meet at the cafe"], made);
        Assert.True(note.HasChanges);
        Assert.False(New().WasKept);
        // Opened from the inventory, where it is empty so far
        Assert.Equal("Meet at the café\nat eight", new NoteWriter(_drafts, id, "Meet at the cafe", string.Empty, []).Text);

        var stored = new List<(Guid, string)>();
        await note.SaveAsync(Create, (item, text) =>
        {
            stored.Add((item, text));
            return Task.CompletedTask;
        });
        Assert.Single(made);
        Assert.Equal([(id, "Meet at the café\nat eight")], stored);
        Assert.False(note.HasChanges);
        Assert.Null(_drafts.Read(id, Guid.Empty));
    }

    [Fact]
    public async Task WhatWasNotCreatedStaysANewNote()
    {
        var note = New();
        note.Text = "words";
        await Assert.ThrowsAsync<TimeoutException>(() => note.SaveAsync(static _ => throw new TimeoutException(), static (_, _) => Task.CompletedTask));
        Assert.True(note.IsNew);
        Assert.Equal("words", New().Text);
    }

    [Fact]
    public void ChangesOfANotecardAreKeptUntilItIsAsBefore()
    {
        var id = Guid.NewGuid();
        var note = new NoteWriter(_drafts, id, "Rules", "one", []) { Text = "one two" };
        note.Keep();
        Assert.True(new NoteWriter(_drafts, id, "Rules", "one", []).WasKept);
        note.Text = "one";
        note.Keep();
        Assert.False(new NoteWriter(_drafts, id, "Rules", "one", []).WasKept);
    }

    [Fact]
    public void ANameTheGridCannotKeepIsToldBeforeSaving()
    {
        var note = New();
        note.Text = "words";
        Assert.Null(note.Problem);
        note.Name = "日本";
        Assert.NotNull(note.Problem);
        note.Name = "Café";
        Assert.Null(note.Problem);
        note.Text = new string('a', 70000);
        Assert.NotNull(note.Problem);
    }

    [Theory]
    [InlineData("", "New note")]
    [InlineData("\n  \n---\n Second line \nthird", "Second line")]
    [InlineData("日本\nplain", "plain")]
    [InlineData("a|b", "ab")]
    [InlineData("This first line is a good deal longer than any name in the inventory can be", "This first line is a good deal longer than any name in the")]
    public void WithoutANameTheFirstLineServes(string text, string expected)
    {
        var name = NoteWriter.NameFrom(text);
        Assert.Equal(expected, name);
        Assert.Null(InventoryNames.Problem(name));
    }

    private NoteWriter New() => new(_drafts, Guid.Empty, string.Empty, string.Empty, []);
}

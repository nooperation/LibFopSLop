using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ItemNotesTests
{
    private static readonly Guid s_item = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void NotesComeBackFromTheFile()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), ItemNotes.FileName);
        try
        {
            var notes = new ItemNotes();
            Assert.True(notes.Set(s_item, "  from the harbour market\n"));
            Assert.False(notes.Set(s_item, "from the harbour market"));
            notes.Save(path);

            var read = new ItemNotes();
            read.Load(path);
            Assert.Equal("from the harbour market", read.Find(s_item));
            Assert.True(read.Set(s_item, " "));
            Assert.Null(read.Find(s_item));
            Assert.False(read.Set(s_item, string.Empty));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void LongNotesAreCut()
    {
        var notes = new ItemNotes();
        notes.Set(s_item, new string('a', ItemNotes.LongestText + 5));
        Assert.Equal(ItemNotes.LongestText, notes.Find(s_item)!.Length);
    }
}

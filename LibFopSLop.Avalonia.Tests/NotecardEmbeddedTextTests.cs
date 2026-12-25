using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Tests;

public sealed class NotecardEmbeddedTextTests
{
    private static readonly Guid Creator = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private static NotecardEmbeddedItem Item(int index, string type, string name, string description = "")
    {
        return NotecardCodec.CreateEmbeddedItem(index, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), type, type, name, description,
            Creator, Creator, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF);
    }

    [Fact]
    public void EmbeddedCharactersShowAsTokensAndSaveBackUnchanged()
    {
        var landmark = Item(0, "landmark", "Furry Sim Landing Point");
        var notecard = Item(1, "notecard", "Rules");
        var stored = $"Land at {landmark.Character}.\nRead {notecard.Character} first.\n";
        var rows = NotecardEmbeddedText.Rows([landmark, notecard]);

        var display = NotecardEmbeddedText.ToDisplay(stored, rows);

        Assert.Equal("Land at ⟦Landmark: Furry Sim Landing Point⟧.\nRead ⟦Notecard: Rules⟧ first.\n", display);
        Assert.Equal(stored, NotecardEmbeddedText.ToStored(display, rows));
    }

    [Fact]
    public void EditsAroundTokensKeepThemAndABrokenTokenIsPlainText()
    {
        var landmark = Item(0, "landmark", "Home");
        var rows = NotecardEmbeddedText.Rows([landmark]);
        var display = NotecardEmbeddedText.ToDisplay($"A {landmark.Character} B", rows);

        Assert.Equal($"New A {landmark.Character} B!", NotecardEmbeddedText.ToStored("New " + display + "!", rows));
        Assert.Equal("A ⟦Landmark: Hom B", NotecardEmbeddedText.ToStored("A ⟦Landmark: Hom B", rows));
    }

    [Fact]
    public void ReplacingLeavesTheNamesOfItemsAlone()
    {
        var rows = NotecardEmbeddedText.Rows([Item(0, "landmark", "Home home")]);
        var text = $"home {rows[0].Token} home";
        var kept = NotecardEmbeddedText.TokenRanges(text, rows);
        Assert.Equal((5, 5 + rows[0].Token.Length), Assert.Single(kept));
        Assert.Equal(($"shop {rows[0].Token} shop", 2), ScriptEditorText.ReplaceAll(text, "home", "shop", caseInsensitive: true, kept));

        var inside = text.IndexOf("home", 6, StringComparison.Ordinal);
        var (same, replaced, next) = ScriptEditorText.ReplaceNext(text, "home", "shop", inside, 4, caseInsensitive: false, kept: kept);
        Assert.False(replaced);
        Assert.Equal(text, same);
        Assert.Equal(text.LastIndexOf("home", StringComparison.Ordinal), next);
    }

    [Fact]
    public void AnEmbeddedCharacterWithoutItsItemStaysInTheText()
    {
        var orphan = char.ConvertFromUtf32(NotecardCodec.FirstEmbeddedChar + 7);
        var rows = NotecardEmbeddedText.Rows([Item(0, "texture", "Picture")]);

        Assert.Equal($"x{orphan}y", NotecardEmbeddedText.ToDisplay($"x{orphan}y", rows));
    }

    [Theory]
    [InlineData("texture", NotecardEmbeddedOpen.Texture)]
    [InlineData("sound", NotecardEmbeddedOpen.Sound)]
    [InlineData("landmark", NotecardEmbeddedOpen.Landmark)]
    [InlineData("callcard", NotecardEmbeddedOpen.CallingCard)]
    [InlineData("material", NotecardEmbeddedOpen.Material)]
    [InlineData("notecard", NotecardEmbeddedOpen.CopyDialog)]
    [InlineData("lsltext", NotecardEmbeddedOpen.CopyDialog)]
    [InlineData("object", NotecardEmbeddedOpen.CopyDialog)]
    [InlineData("gesture", NotecardEmbeddedOpen.CopyDialog)]
    [InlineData("settings", NotecardEmbeddedOpen.CopyDialog)]
    [InlineData("lslbyte", NotecardEmbeddedOpen.None)]
    public void OpeningFollowsTheOfficialPerTypeDispatch(string type, NotecardEmbeddedOpen expected)
    {
        Assert.Equal(expected, NotecardEmbeddedText.OpenActionFor(type));
    }

    [Fact]
    public void ACallingCardOpensTheDescribedResidentElseItsCreator()
    {
        var described = Guid.NewGuid();

        Assert.Equal(described, NotecardEmbeddedText.CallingCardProfileId(Item(0, "callcard", "Friend", described.ToString())));
        Assert.Equal(Creator, NotecardEmbeddedText.CallingCardProfileId(Item(0, "callcard", "Friend")));
    }
}

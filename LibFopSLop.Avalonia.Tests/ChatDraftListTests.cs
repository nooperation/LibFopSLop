using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ChatDraftListTests
{
    private static readonly Guid s_account = Guid.NewGuid();

    [Fact]
    public void OpenChatsReplaceTheirDraftsAndTheOthersStay()
    {
        var (written, sent, closed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var foreign = new ChatDraft(Guid.NewGuid(), written, "someone else's");
        var before = new[] { foreign, new ChatDraft(s_account, written, "old"), new ChatDraft(s_account, sent, "sent since"), new ChatDraft(s_account, closed, "closed") };

        var after = ChatDraftList.Update(before, s_account, new Dictionary<Guid, string> { [written] = "new", [sent] = "", [Guid.Empty] = "  " });

        Assert.Equal([foreign, new ChatDraft(s_account, closed, "closed"), new ChatDraft(s_account, written, "new")], after);
    }

    [Fact]
    public void TheListAndEachTextHaveALimit()
    {
        var open = Enumerable.Range(0, ChatDraftList.MostDrafts + 5).ToDictionary(static _ => Guid.NewGuid(), static _ => new string('a', ChatDraftList.MostCharacters + 1));

        var after = ChatDraftList.Update([], s_account, open);

        Assert.Equal(ChatDraftList.MostDrafts, after.Count);
        Assert.All(after, static draft => Assert.Equal(ChatDraftList.MostCharacters, draft.Text.Length));
    }

    [Fact]
    public void FriendsAreSortedWithTheRightsOfBothSides()
    {
        using var writer = new StringWriter();
        FriendListFile.Write(writer, [new("Zoe", Guid.Empty, 1, 6, []), new("=Ann", Guid.Empty, 7, 0, ["Work", "Fun"])]);

        var lines = writer.ToString().Split(Environment.NewLine);
        Assert.StartsWith("\"Name\",\"UUID\"", lines[0], StringComparison.Ordinal);
        Assert.Equal($"\"'=Ann\",\"{Guid.Empty}\",\"yes\",\"yes\",\"yes\",\"no\",\"no\",\"no\",\"Work; Fun\"", lines[1]);
        Assert.Equal($"\"Zoe\",\"{Guid.Empty}\",\"yes\",\"no\",\"no\",\"no\",\"yes\",\"yes\",\"\"", lines[2]);
    }
}

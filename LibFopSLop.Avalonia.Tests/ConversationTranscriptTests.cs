using System.Collections.Specialized;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests;

public sealed class ConversationTranscriptTests
{
    private static readonly ViewerSettings PlainSettings = new() { ShowTimestamps = false };
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static ChatMessage Message(string text, Guid? sender = null, DateTimeOffset? timestamp = null, bool isHistory = false)
    {
        return ChatMessage.Create(
            timestamp ?? BaseTime,
            sender ?? Guid.Empty,
            "Alex",
            text,
            ChatMessageKind.Nearby,
            false,
            PlainSettings,
            isHistory: isHistory);
    }

    [Fact]
    public void AddMessageTrimsOldestRowsBeyondTheCap()
    {
        var conversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        var all = new List<ChatMessage>();
        for (var index = 0; index < ConversationViewModel.MaxTranscriptMessages + 5; index++)
        {
            var message = Message($"line {index}", timestamp: BaseTime.AddSeconds(index));
            all.Add(message);
            conversation.AddMessage(message, markUnread: false, isActive: true);
        }

        Assert.Equal(ConversationViewModel.MaxTranscriptMessages, conversation.Messages.Count);
        Assert.Equal(ConversationViewModel.MaxTranscriptMessages, conversation.DisplayMessages.Count);
        Assert.Same(all[5], conversation.Messages[0]);
        Assert.Same(all[^1], conversation.Messages[^1]);
        Assert.Equal(conversation.Messages, conversation.DisplayMessages);
    }

    [Fact]
    public void TrimNotifiesOneAddAndOneFrontRemovePerMessageAtTheCap()
    {
        var conversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        for (var index = 0; index < ConversationViewModel.MaxTranscriptMessages; index++)
        {
            conversation.AddMessage(Message($"line {index}"), markUnread: false, isActive: true);
        }

        var events = new List<NotifyCollectionChangedEventArgs>();
        conversation.DisplayMessages.CollectionChanged += (_, e) => events.Add(e);
        var oldest = conversation.DisplayMessages[0];
        var latest = Message("newest");
        conversation.AddMessage(latest, markUnread: false, isActive: true);

        Assert.Equal(2, events.Count);
        Assert.Equal(NotifyCollectionChangedAction.Add, events[0].Action);
        Assert.Equal(ConversationViewModel.MaxTranscriptMessages, events[0].NewStartingIndex);
        Assert.Same(latest, events[0].NewItems![0]);
        Assert.Equal(NotifyCollectionChangedAction.Remove, events[1].Action);
        Assert.Equal(0, events[1].OldStartingIndex);
        Assert.Same(oldest, events[1].OldItems![0]);
    }

    [Fact]
    public void TrimKeepsFilteredRowsAnOrderedSubset()
    {
        var conversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        conversation.FilterText = "even";
        for (var index = 0; index < ConversationViewModel.MaxTranscriptMessages + 10; index++)
        {
            var text = index % 2 == 0 ? $"even {index}" : $"odd {index}";
            conversation.AddMessage(Message(text), markUnread: false, isActive: true);
        }

        Assert.Equal(ConversationViewModel.MaxTranscriptMessages, conversation.Messages.Count);
        var expected = conversation.Messages.Where(message => message.Text.StartsWith("even", StringComparison.Ordinal)).ToList();
        Assert.Equal(expected, conversation.DisplayMessages);
        Assert.Equal("even 10", conversation.DisplayMessages[0].Text);
    }

    [Fact]
    public void PrependHistoryRaisesOneResetAndSkipsShownDuplicates()
    {
        var sender = Guid.NewGuid();
        var conversation = new ConversationViewModel(ConversationKind.Direct, sender, "Alex");
        var live = Message("hello", sender, BaseTime);
        conversation.AddMessage(live, markUnread: false, isActive: true);

        var resets = 0;
        var otherEvents = 0;
        conversation.DisplayMessages.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                resets++;
            }
            else
            {
                otherEvents++;
            }
        };

        var olderA = Message("first", sender, BaseTime.AddMinutes(-30), isHistory: true);
        var olderB = Message("second", sender, BaseTime.AddMinutes(-20), isHistory: true);
        var repeat = Message("hello", sender, BaseTime.AddMinutes(-2), isHistory: true);
        conversation.PrependHistory([olderA, olderB, repeat]);

        Assert.Equal(1, resets);
        Assert.Equal(0, otherEvents);
        Assert.Equal(new[] { olderA, olderB, live }, conversation.Messages);
        Assert.Equal(new[] { olderA, olderB, live }, conversation.DisplayMessages);
        Assert.True(conversation.HistoryLoaded);
    }

    [Fact]
    public void PrependHistoryKeepsLaterOfTwoRepeatedHistoryRows()
    {
        var sender = Guid.NewGuid();
        var conversation = new ConversationViewModel(ConversationKind.Direct, sender, "Alex");
        var earlier = Message("ping", sender, BaseTime.AddMinutes(-3), isHistory: true);
        var later = Message("ping", sender, BaseTime.AddMinutes(-1), isHistory: true);
        var distant = Message("ping", sender, BaseTime.AddMinutes(-60), isHistory: true);

        conversation.PrependHistory([distant, earlier, later]);

        Assert.Equal(new[] { distant, later }, conversation.Messages);
    }

    [Fact]
    public void PrependHistoryInsertsOnlyTheNewestPage()
    {
        var conversation = new ConversationViewModel(ConversationKind.Group, Guid.NewGuid(), "Group");
        var history = Enumerable.Range(0, 150)
            .Select(index => Message($"history {index}", timestamp: BaseTime.AddMinutes(index - 200), isHistory: true))
            .ToList();

        conversation.PrependHistory(history);

        Assert.Equal(ConversationViewModel.MaxHistoryPageMessages, conversation.Messages.Count);
        Assert.Same(history[50], conversation.Messages[0]);
        Assert.Same(history[^1], conversation.Messages[^1]);
    }

    [Fact]
    public void OlderPagesGoAboveAndKeepWhatIsRepeatedInThem()
    {
        var sender = Guid.NewGuid();
        var conversation = new ConversationViewModel(ConversationKind.Direct, sender, "Alex");
        var known = Message("known", sender, BaseTime.AddHours(-1), isHistory: true);
        var away = Message("while you were away", sender, BaseTime.AddHours(-3));
        conversation.PrependHistory([known]);
        conversation.AddMessage(away, markUnread: false, isActive: true);
        conversation.NoteOlder("cursor", hasOlder: true);
        var inserting = false;
        conversation.DisplayMessages.CollectionChanged += (_, _) => inserting = conversation.IsInsertingOlder;

        // Two equal lines close together are two messages; the one that also came as an offline message is one
        var added = conversation.InsertOlder(
        [
            Message("ok", sender, BaseTime.AddHours(-5), isHistory: true),
            Message("ok", sender, BaseTime.AddHours(-5).AddSeconds(20), isHistory: true),
            Message("while you were away", sender, BaseTime.AddHours(-3), isHistory: true),
        ]);

        Assert.Equal(2, added);
        Assert.True(inserting);
        Assert.False(conversation.IsInsertingOlder);
        Assert.Equal(["ok", "ok", "known", "while you were away"], conversation.Messages.Select(static message => message.Text));
    }

    [Fact]
    public void OlderPagesRaiseTheCapSoThatNewLinesDoNotDropThem()
    {
        var conversation = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex");
        for (var page = 0; page < 12; page++)
        {
            conversation.InsertOlder([.. Enumerable.Range(0, 100).Select(index => Message($"{page} {index}", timestamp: BaseTime.AddDays(-page), isHistory: true))]);
        }

        conversation.AddMessage(Message("new"), markUnread: false, isActive: true);

        Assert.Equal(1201, conversation.Messages.Count);
        Assert.Equal("11 0", conversation.Messages[0].Text);
    }

    [Fact]
    public void AClearedChatCanShowWhatTheGridKeepsAgain()
    {
        var conversation = new ConversationViewModel(ConversationKind.Direct, Guid.NewGuid(), "Alex");
        conversation.NoteOlder("cursor", hasOlder: false);

        conversation.ClearTranscript();

        Assert.True(conversation.HasOlder);
        Assert.Null(conversation.OlderCursor);
    }

    [Fact]
    public void PrependHistoryRespectsTheTranscriptCap()
    {
        var conversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        for (var index = 0; index < ConversationViewModel.MaxTranscriptMessages - 10; index++)
        {
            conversation.AddMessage(Message($"live {index}"), markUnread: false, isActive: true);
        }

        var history = Enumerable.Range(0, 30)
            .Select(index => Message($"history {index}", timestamp: BaseTime.AddHours(-1), isHistory: true))
            .ToList();
        conversation.PrependHistory(history);

        Assert.Equal(ConversationViewModel.MaxTranscriptMessages, conversation.Messages.Count);
        Assert.Same(history[20], conversation.Messages[0]);
        Assert.Equal("live 0", conversation.Messages[10].Text);
    }

    [Fact]
    public void FilterChangeRaisesOneReset()
    {
        var conversation = new ConversationViewModel(ConversationKind.Nearby, Guid.Empty, "Nearby");
        for (var index = 0; index < 20; index++)
        {
            conversation.AddMessage(Message(index % 3 == 0 ? $"apple {index}" : $"pear {index}"), markUnread: false, isActive: true);
        }

        var events = new List<NotifyCollectionChangedAction>();
        conversation.DisplayMessages.CollectionChanged += (_, e) => events.Add(e.Action);
        conversation.FilterText = "apple";

        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, events);
        Assert.Equal(7, conversation.DisplayMessages.Count);
        Assert.All(conversation.DisplayMessages, message => Assert.StartsWith("apple", message.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void ContainsRecentMessageFindsOnlyRowsInsideTheWindow()
    {
        var sender = Guid.NewGuid();
        var conversation = new ConversationViewModel(ConversationKind.Group, Guid.NewGuid(), "Group");
        conversation.AddMessage(Message("invite", sender, DateTimeOffset.Now.AddSeconds(-5)), markUnread: false, isActive: true);
        conversation.AddMessage(Message("old", sender, DateTimeOffset.Now.AddMinutes(-5)), markUnread: false, isActive: true);

        Assert.True(conversation.ContainsRecentMessage(sender, "invite", TimeSpan.FromSeconds(15)));
        Assert.False(conversation.ContainsRecentMessage(sender, "old", TimeSpan.FromSeconds(15)));
        Assert.False(conversation.ContainsRecentMessage(Guid.NewGuid(), "invite", TimeSpan.FromSeconds(15)));
    }
}

using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldChatLineTests
    {
        private static ChatMessage Line(string text, ChatMessageKind kind = ChatMessageKind.Nearby, ChatSenderKind sender = ChatSenderKind.Agent)
        {
            return ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Alex Resident", text, kind, isOwn: false, new ViewerSettings { ShowTimestamps = true }, "Builders", sender);
        }

        [Theory]
        [InlineData(WorldChatLineChoice.None, ConversationKind.Nearby, false)]
        [InlineData(WorldChatLineChoice.Nearby, ConversationKind.Nearby, true)]
        [InlineData(WorldChatLineChoice.Nearby, ConversationKind.Direct, false)]
        [InlineData(WorldChatLineChoice.NearbyAndMessages, ConversationKind.Direct, true)]
        [InlineData(WorldChatLineChoice.NearbyAndMessages, ConversationKind.Group, false)]
        [InlineData(WorldChatLineChoice.Everything, ConversationKind.Group, true)]
        public void TheChoiceDecidesWhichChatsAreShown(WorldChatLineChoice choice, ConversationKind conversation, bool expected)
        {
            Assert.Equal(expected, WorldChatLineList.Wants(choice, conversation, Line("hello"), chatBubbles: false));
        }

        [Fact]
        public void ComingsAndGoingsAndWhatABubbleShowsAreLeftOut()
        {
            const WorldChatLineChoice All = WorldChatLineChoice.Everything;
            Assert.False(WorldChatLineList.Wants(All, ConversationKind.Nearby, Line("entered the region", ChatMessageKind.Presence), chatBubbles: false));
            Assert.False(WorldChatLineList.Wants(All, ConversationKind.Nearby, Line("hello"), chatBubbles: true));
            Assert.True(WorldChatLineList.Wants(All, ConversationKind.Nearby, Line("hello", sender: ChatSenderKind.Object), chatBubbles: true));
        }

        [Fact]
        public void LinesFadeAndLeaveAndTheOldestMakesRoom()
        {
            var list = new WorldChatLineList();
            for (var index = 0; index <= WorldChatLineList.MaximumLines; index++)
            {
                list.Add(Line($"line {index}"), TimeSpan.FromSeconds(index));
            }

            Assert.Equal(WorldChatLineList.MaximumLines, list.Lines.Count);
            Assert.Equal("line 1", list.Lines[0].Text);
            Assert.Equal("Alex Resident:", list.Lines[0].Sender);
            list.Update(TimeSpan.FromSeconds(22.5));
            Assert.Equal(0.5, list.Lines[0].Opacity, 3);
            Assert.Equal(1, list.Lines[^1].Opacity);
            list.Update(TimeSpan.FromSeconds(24));
            Assert.Equal("line 2", list.Lines[0].Text);
            list.Update(TimeSpan.FromSeconds(60));
            Assert.Empty(list.Lines);
        }

        [Fact]
        public void AMessageNamesItsSenderAndTheViewerItselfDoesNot()
        {
            var list = new WorldChatLineList();
            list.Add(ChatMessage.Create(DateTimeOffset.Now, Guid.Empty, "System", "Saved.", ChatMessageKind.System, isOwn: false, new ViewerSettings(), null), TimeSpan.Zero);
            list.Add(Line("hello", ChatMessageKind.Group), TimeSpan.Zero);
            Assert.False(list.Lines[0].HasSender);
            Assert.Equal("[Builders] Alex Resident:", list.Lines[1].Sender);
            Assert.True(list.Lines[1].IsMessage);
            list.Add(ChatMessage.Create(DateTimeOffset.Now, Guid.NewGuid(), "Me", "hi", ChatMessageKind.Direct, isOwn: true, new ViewerSettings(), "Alex Resident"), TimeSpan.Zero);
            Assert.Equal("To Alex Resident:", list.Lines[2].Sender);
        }

        [Fact]
        public void WhatAnObjectRepeatsIsCountedInTheLineThatShowsIt()
        {
            var list = new WorldChatLineList();
            var id = Guid.NewGuid();
            ChatMessage Say(string text) => ChatMessage.Create(DateTimeOffset.Now, id, "Bell", text, ChatMessageKind.Shout, isOwn: false, new ViewerSettings(), null, senderKind: ChatSenderKind.Object);
            for (var second = 0; second < 20; second++)
            {
                list.Add(Say("Ding"), TimeSpan.FromSeconds(second), joinRepeats: true);
                if (second < 3)
                {
                    list.Add(Say("Dong"), TimeSpan.FromSeconds(second), joinRepeats: true);
                }
            }

            Assert.Equal(["Ding (×20)", "Dong (×3)"], list.Lines.Select(line => line.Text));
            list.Update(TimeSpan.FromSeconds(30));
            Assert.Equal("Ding (×20)", Assert.Single(list.Lines).Text);
        }

        [Fact]
        public void LongTextIsCutWithoutSplittingACharacter()
        {
            var list = new WorldChatLineList();
            list.Add(Line(new string('a', WorldChatLineList.MaximumText - 1) + "😀 end"), TimeSpan.Zero);
            Assert.Equal(new string('a', WorldChatLineList.MaximumText - 1) + "…", list.Lines[0].Text);
        }
    }
}

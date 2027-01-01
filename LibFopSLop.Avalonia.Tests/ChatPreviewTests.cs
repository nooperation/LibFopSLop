using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ChatPreviewTests
    {
        private static readonly Guid s_alex = Guid.Parse("11111111-0000-0000-0000-000000000001");

        private static ChatMessage Said(string name, string text, bool isOwn = false, ChatMessageKind kind = ChatMessageKind.Direct, Guid? sender = null) =>
            ChatMessage.Create(DateTimeOffset.UnixEpoch, sender ?? s_alex, name, text, kind, isOwn, new ViewerSettings());

        private static string? Preview(bool withNames, params ChatMessage[] messages) => ChatPreview.Of(messages, "Me (me.resident)", withNames, null)?.Text;

        [Fact]
        public void OwnWordsAreTold()
        {
            Assert.Equal("You: on my way", Preview(false, Said("Alex", "where are you"), Said("Me", "on my way", isOwn: true)));
            Assert.Equal("You: on my way", Preview(true, Said("Me", "on my way", isOwn: true)));
        }

        [Fact]
        public void OthersAreNamedWhereThereAreSeveral()
        {
            Assert.Equal("hello", Preview(false, Said("Alex", "hello")));
            Assert.Equal("Alex: hello", Preview(true, Said("Alex", "hello")));
            Assert.Equal("one two", Preview(false, Said("Alex", "one\ntwo")));
        }

        [Fact]
        public void EmotesReadAsASentence()
        {
            Assert.Equal("Alex waves", Preview(false, Said("Alex", "/me waves")));
            Assert.Equal("Me waves", Preview(true, Said("Me", "/me waves", isOwn: true)));
        }

        [Fact]
        public void WhatTheViewerWroteIsLeftOut()
        {
            var note = Said("Second Life", "User not online", kind: ChatMessageKind.System, sender: Guid.Empty);
            Assert.Equal("You: hi", Preview(false, Said("Me", "hi", isOwn: true), note));
            Assert.Null(Preview(true, note));
            Assert.Null(Preview(true));
        }

        [Fact]
        public void LinesOfTheLogAreReadAgain()
        {
            var time = DateTimeOffset.UnixEpoch;
            Assert.Equal("Alex (alex.resident): hello", Preview(true, ChatMessage.CreateLogged(time, "[10:05] Alex (alex.resident): hello")));
            Assert.Equal("You: hello", Preview(true, ChatMessage.CreateLogged(time, "[10:05] Me (me.resident): hello")));
            Assert.Equal("You: hello", Preview(true, ChatMessage.CreateLogged(time, "[10:05] Me (me.resident): hello"), ChatMessage.CreateLogged(time, "[10:06] System: You are signed in.")));
        }
    }
}

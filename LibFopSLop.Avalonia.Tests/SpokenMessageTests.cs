using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SpokenMessageTests
    {
        private const string Address = "secondlife:///app/agent/a2e76fcd-9360-4f6d-a924-000000000003/about";

        private static ChatMessage Message(string text) =>
            ChatMessage.Create(DateTimeOffset.UnixEpoch, Guid.NewGuid(), "Ada Resident", text, ChatMessageKind.Nearby, isOwn: false, new ViewerSettings());

        [Fact]
        public void ALinkIsReadByItsNameNotItsAddress()
        {
            var message = Message($"Ask {Address} or {Address} now");
            var text = message.MessageText;
            var first = text.IndexOf(Address, StringComparison.Ordinal);
            var second = text.LastIndexOf(Address, StringComparison.Ordinal);
            var spoken = SpokenMessage.Of(message, [new(first, first + Address.Length, "Ada", false), new(second, second + Address.Length, "Bob", true)], string.Empty);
            Assert.EndsWith("Ask Ada or Bob (careful, suspicious link) now", spoken, StringComparison.Ordinal);
            Assert.DoesNotContain("app/agent", spoken, StringComparison.Ordinal);
        }

        [Fact]
        public void TheDayAndNewMessagesComeFirst()
        {
            var message = Message("Hello");
            Assert.Equal("Today, New messages. " + message.AccessibleText, SpokenMessage.Of(message, [], "Today, New messages"));
        }

        [Fact]
        public void HowToReadOnIsSaidOnce()
        {
            Assert.Equal(string.Empty, SpokenMessage.Help(0, isFirst: false));
            Assert.Contains("2 links", SpokenMessage.Help(2, isFirst: false), StringComparison.Ordinal);
            Assert.Contains("Up and Down", SpokenMessage.Help(0, isFirst: true), StringComparison.Ordinal);
        }
    }
}

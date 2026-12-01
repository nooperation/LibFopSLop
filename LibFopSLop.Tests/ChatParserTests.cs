using System.Numerics;
using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class ChatParserTests
    {
        [Fact]
        public void ChatFromSimulatorReadsTheRegionLocalPosition()
        {
            var body = BuildChat("Pat", new Vector3(10.5f, -20.25f, 30.75f), "Hi");
            Assert.True(SimMessages.TryReadChat(body, out var chat));
            Assert.Equal(("Pat", "Hi"), (chat.SenderName, chat.Text));
            Assert.Equal(new Vector3(10.5f, -20.25f, 30.75f), chat.Position);
            Assert.Equal(((byte)1, (byte)1, (byte)1), (chat.SourceType, chat.ChatType, chat.Audible));

            // Truncating any part of the fixed block must fail rather than read a shifted position.
            Assert.False(SimMessages.TryReadChat(body[..^4], out _));
            Assert.False(SimMessages.TryReadChat(body[..40], out _));
        }

        private static byte[] BuildChat(string name, Vector3 position, string text)
        {
            var body = new List<byte>();
            AddField(body, name, oneByteLength: true);
            body.AddRange(new byte[16]);
            body.AddRange(new byte[16]);
            body.Add(1);
            body.Add(1);
            body.Add(1);
            body.AddRange(BitConverter.GetBytes(position.X));
            body.AddRange(BitConverter.GetBytes(position.Y));
            body.AddRange(BitConverter.GetBytes(position.Z));
            AddField(body, text, oneByteLength: false);
            return body.ToArray();
        }

        private static void AddField(List<byte> body, string value, bool oneByteLength)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            if (oneByteLength == true)
            {
                body.Add(checked((byte)(bytes.Length + 1)));
            }
            else
            {
                body.AddRange(BitConverter.GetBytes(checked((ushort)(bytes.Length + 1))));
            }

            body.AddRange(bytes);
            body.Add(0);
        }
    }
}

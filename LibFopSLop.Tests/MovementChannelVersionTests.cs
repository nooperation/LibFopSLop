using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Protocol.Wire;
using Xunit;

namespace LibFopSLop.Tests
{
    public sealed class MovementChannelVersionTests
    {
        private static byte[] Body(string version, bool terminate = true)
        {
            var text = Encoding.UTF8.GetBytes(version);
            var length = text.Length + (terminate && text.Length > 0 ? 1 : 0);
            var body = new byte[70 + length];
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(68), (ushort)length);
            text.CopyTo(body, 70);
            return body;
        }

        [Fact]
        public void ReadsTheSimDataChannelVersion()
        {
            Assert.Equal("Second Life Server 2026-11-20.123456", SimMessages.ReadMovementChannelVersion(Body("Second Life Server 2026-11-20.123456")));
            Assert.Equal("Unterminated", SimMessages.ReadMovementChannelVersion(Body("Unterminated", terminate: false)));
        }

        [Fact]
        public void EmptyOrMalformedBodiesYieldNull()
        {
            Assert.Null(SimMessages.ReadMovementChannelVersion(Body(string.Empty)));
            Assert.Null(SimMessages.ReadMovementChannelVersion(new byte[69]));
            var wrongLength = Body("abc");
            BinaryPrimitives.WriteUInt16LittleEndian(wrongLength.AsSpan(68), 9);
            Assert.Null(SimMessages.ReadMovementChannelVersion(wrongLength));
        }
    }
}

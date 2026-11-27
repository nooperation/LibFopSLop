using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class SimulatorAlertTests
    {
        [Fact]
        public void StructuredAlertsPreserveNotificationParametersAndValidateRecipients()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            WriteString(writer, "ALERT: FailedToPlaceObject");
            writer.Write((byte)1);
            WriteString(writer, "FailedToPlaceObject");
            WriteString(writer, "<llsd><map/></llsd>");
            writer.Write((byte)1);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            var body = stream.ToArray();
            var packet = new Packet(MessageId.AlertMessage, 1, body, PacketFlags.Reliable, []);
            Assert.True(SimMessages.TryReadAlert(packet, GridFixture.Agent, out var alert));
            Assert.Equal("FailedToPlaceObject", Assert.Single(alert.Information).Name);
            Assert.Equal("<llsd><map/></llsd>", Assert.Single(alert.Information).ExtraParameters);
            Assert.False(alert.Modal);
            Assert.False(SimMessages.TryReadAlert(packet, GridFixture.Session, out _));
            Assert.False(SimMessages.TryReadAlert(packet with { Body = body[..^1] }, GridFixture.Agent, out _));
        }

        [Fact]
        public void AgentAlertsPreserveModalStateAndRejectMalformedOrMismatchedMessages()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(true);
            WriteString(writer, "Fixture alert");
            var body = stream.ToArray();
            var packet = new Packet(MessageId.AgentAlertMessage, 1, body, PacketFlags.Reliable, []);
            Assert.True(SimMessages.TryReadAlert(packet, GridFixture.Agent, out var alert));
            Assert.True(alert.Modal);
            Assert.True(alert.AgentOnly);
            Assert.Equal("Fixture alert", alert.Message);
            Assert.False(SimMessages.TryReadAlert(packet, GridFixture.Session, out _));
            Assert.False(SimMessages.TryReadAlert(packet with { Body = [.. body, 0] }, GridFixture.Agent, out _));
        }

        private static void WriteString(BinaryWriter writer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text + "\0");
            writer.Write(checked((byte)bytes.Length));
            writer.Write(bytes);
        }
    }
}

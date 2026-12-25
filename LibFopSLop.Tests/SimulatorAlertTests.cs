using System.Text;
using LibFopSLop.Protocol;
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

        [Theory]
        [InlineData("xml")]
        [InlineData("notation")]
        [InlineData("binary")]
        public void RegionRestartParametersDecodeFromEveryLlsdEncoding(string encoding)
        {
            var map = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["NAME"] = new LlsdXml.Scalar<string>("Ahern"),
                ["MINUTES"] = new LlsdXml.Scalar<int>(5),
            });
            var payload = encoding switch
            {
                "xml" => Encoding.UTF8.GetBytes(LlsdXml.Write(map)),
                "notation" => Encoding.UTF8.GetBytes(LlsdNotation.Write(map, includeHeader: false)),
                _ => LlsdBinary.Write(map),
            };

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            WriteString(writer, "RegionRestartMinutes");
            writer.Write((byte)1);
            WriteString(writer, "RegionRestartMinutes");
            writer.Write(checked((byte)payload.Length));
            writer.Write(payload);
            var packet = new Packet(MessageId.AlertMessage, 1, stream.ToArray(), PacketFlags.Reliable, []);

            Assert.True(SimMessages.TryReadAlert(packet, GridFixture.Agent, out var alert));
            var info = Assert.Single(alert.Information);
            Assert.Equal("Ahern", info.Parameters["NAME"]);
            Assert.Equal("5", info.Parameters["MINUTES"]);
        }

        [Fact]
        public void TheXmlHeaderOfALiveRegionIsRead()
        {
            var map = LlsdSerialized.ReadStringMap("<? LLSD/XML ?>\n<llsd><map><key>_region_access</key><integer>21</integer></map></llsd>\n"u8);
            Assert.Equal("21", map["_region_access"]);
        }

        [Fact]
        public void MalformedOrEmptyParametersDecodeToAnEmptyMap()
        {
            Assert.Empty(LlsdSerialized.ReadStringMap(Encoding.UTF8.GetBytes("<llsd><map><key>A</key>")));
            Assert.Empty(LlsdSerialized.ReadStringMap(ReadOnlySpan<byte>.Empty));
            Assert.Empty(LlsdSerialized.ReadStringMap(Encoding.UTF8.GetBytes("\0\0")));
            Assert.Equal("x", LlsdSerialized.ReadStringMap(Encoding.UTF8.GetBytes("<? llsd/notation ?>\n{'A':'x'}\0"))["A"]);
        }

        private static void WriteString(BinaryWriter writer, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text + "\0");
            writer.Write(checked((byte)bytes.Length));
            writer.Write(bytes);
        }
    }
}

using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // Mirrors the legacy region document the live grid returned for Sandbox Island.
        private const string EnvironmentDocument = """
            <llsd><map><key>environment</key><map>
            <key>name</key><string>Region (legacy)</string>
            <key>env_version</key><integer>1</integer>
            <key>is_default</key><boolean>false</boolean>
            <key>parcel_id</key><integer>-1</integer>
            <key>day_length</key><integer>14400</integer>
            <key>day_offset</key><integer>57600</integer>
            <key>flags</key><integer>0</integer>
            <key>track_altitudes</key><array><real>1000</real><real>2000</real><real>3000</real></array>
            <key>day_cycle</key><map>
            <key>name</key><string>Region (legacy)</string>
            <key>type</key><string>daycycle</string>
            <key>tracks</key><array>
            <array><map><key>key_keyframe</key><real>0</real><key>key_name</key><string>water0</string></map></array>
            <array>
            <map><key>key_keyframe</key><real>0</real><key>key_name</key><string>skyA</string></map>
            <map><key>key_keyframe</key><real>0.5</real><key>key_name</key><string>skyB</string></map>
            </array>
            </array>
            <key>frames</key><map>
            <key>water0</key><map><key>type</key><string>water</string></map>
            <key>skyA</key><map><key>type</key><string>sky</string><key>asset_id</key><string>11111111-2222-3333-4444-555555555555</string></map>
            <key>skyB</key><map><key>type</key><string>sky</string></map>
            </map>
            </map>
            </map></map></llsd>
            """;

        [Fact]
        public async Task RegionEnvironmentIsReadThroughTheCapabilityAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.EnvironmentHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/environment", request.RequestUri!.AbsolutePath);
                Assert.Equal(string.Empty, request.RequestUri.Query);
                return Task.FromResult(GridFixture.Ok(EnvironmentDocument));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var received = client.Subscribe<EnvironmentSettingsReceivedEvent>();
            await using var reader = received.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var settings = await client.Environment.GetRegionAsync(token);
                Assert.Equal("Region (legacy)", settings.Name);
                Assert.Equal(1, settings.EnvironmentVersion);
                Assert.False(settings.IsDefault);
                Assert.Equal(-1, settings.ParcelId);
                Assert.Equal(14400, settings.DayLength);
                Assert.Equal(57600, settings.DayOffset);
                Assert.Equal(new[] { 1000d, 2000d, 3000d }, settings.TrackAltitudes);
                Assert.Equal(2, settings.Tracks.Count);
                Assert.Equal(3, settings.FrameCount);
                var water = Assert.Single(settings.Tracks[0].Keyframes);
                Assert.Equal("water", water.Type);
                Assert.Equal(0, water.Position);
                var sky = settings.Tracks[1].Keyframes;
                Assert.Equal(2, sky.Count);
                Assert.Equal("sky", sky[0].Type);
                Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), sky[0].AssetId);
                Assert.Equal(0.5, sky[1].Position);
                Assert.Null(sky[1].AssetId);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(settings, reader.Current.Settings);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelEnvironmentAddsTheParcelQueryAndRejectsNegativeIds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            string? query = null;
            grid.EnvironmentHandler = (request, _) =>
            {
                query = request.RequestUri!.Query;
                return Task.FromResult(GridFixture.Ok(EnvironmentDocument));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Environment.GetParcelAsync(-1, token));
                var settings = await client.Environment.GetParcelAsync(42, token);
                Assert.Equal("?parcelid=42", query);
                Assert.Equal(2, settings.Tracks.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EnvironmentFailuresBecomeTypedCodes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.EnvironmentHandler = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<EnvironmentException>(() => client.Environment.GetRegionAsync(token));
                Assert.Equal("ExtEnvironmentRefused", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void EnvironmentParserRejectsNonMapsAndMissingEnvelopes()
        {
            Assert.Throws<GridException>(() => EnvironmentSettings.Read(new LlsdXml.Array(Array.Empty<LlsdXml.Value>())));
            var document = System.Xml.Linq.XDocument.Parse(EnvironmentDocument);
            var value = LlsdXml.Read(document);
            var settings = EnvironmentSettings.Read(((LlsdXml.Map)value).Entries["environment"]);
            Assert.Equal(14400, settings.DayLength);
        }

        [Fact]
        public async Task EnvironmentPushesArePublishedFromReliableGenericMessages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var experience = Guid.Parse("33333333-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EnvironmentPushReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var body = GenericMessageBody("PushExpEnvironment", ["{\"action\":\"PushFullEnvironment\"}", "Sky Object", "Fixture Parcel"], experience);
                grid.Simulator.Send(MessageId.GenericMessage, 105, body, PacketFlags.Reliable);
                var push = await ExpectEventAsync<EnvironmentPushReceivedEvent>(reader, item => item.ObjectName == "Sky Object");
                Assert.Equal("Fixture Parcel", push.ParcelName);
                Assert.Equal(experience, push.ExperienceId);
                Assert.Equal(3, push.Parameters.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void GenericMessageReaderMatchesTheWriter()
        {
            var experience = Guid.Parse("33333333-2222-3333-4444-555555555555");
            var body = GenericMessageBody("pickinforequest", [experience.ToString("D"), "second"], experience);
            Assert.True(SimMessages.TryReadGenericMessage(body, out var message));
            Assert.Equal("pickinforequest", message.Method);
            Assert.Equal(experience, message.Invoice);
            Assert.Equal(new[] { experience.ToString("D"), "second" }, message.Parameters);
            Assert.False(SimMessages.TryReadGenericMessage(body[..^4], out _));
            Assert.False(SimMessages.TryReadGenericMessage([0], out _));
            Assert.False(SimMessages.TryReadGenericMessage([1, 2, 3], out _));
            Assert.False(SimMessages.TryReadGenericMessage(GenericMessageBody("SomethingElse", ["one"]), out var other) == false);
            Assert.Equal("SomethingElse", other.Method);
        }

        private static byte[] GenericMessageBody(string method, string[] parameters, Guid? invoice = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            WriteTerminated(writer, method);
            writer.Write((invoice ?? Guid.Empty).ToByteArray(bigEndian: true));
            writer.Write(checked((byte)parameters.Length));
            foreach (var parameter in parameters)
            {
                WriteTerminated(writer, parameter);
            }

            return stream.ToArray();
        }

        private static void WriteTerminated(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}

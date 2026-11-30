using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class OfflineMessageTests
    {
        [Fact]
        public async Task EmptyArrayMeansNothingWaiting()
        {
            using var http = CreateHttp("<llsd><array></array></llsd>");
            var messages = await http.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken);
            Assert.Empty(messages);
        }

        [Fact]
        public async Task NestedAndMapFormsParseTypedFields()
        {
            using var nested = CreateHttp($"""
                <llsd><array><array><map>{MessageXml("Y")}</map></array></array></llsd>
                """);
            var messages = await nested.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken);
            var message = Assert.Single(messages);
            Assert.Equal("Hello offline", message.Message);
            Assert.Equal("Offline Sender", message.FromAgentName);
            Assert.Equal(3, message.Dialog);
            Assert.True(message.FromGroup);
            Assert.Equal(new Vector3(10, 20, 30), message.Position);
            Assert.Equal(4, message.BinaryBucketLength);
            Assert.Equal(4, message.BinaryBucket.Length);
            Assert.Equal(new Guid("11111111-2222-3333-4444-555555555555"), message.SessionId);
            Assert.Equal(1, message.Offline);
            Assert.Equal(77u, message.Timestamp);

            using var mapped = CreateHttp($"""
                <llsd><map><key>messages</key><array><map>{MessageXml("N")}</map></array></map></llsd>
                """);
            var mappedMessages = await mapped.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken);
            Assert.False(Assert.Single(mappedMessages).FromGroup);
        }

        [Fact]
        public async Task MissingBucketDefaultsToOneZeroAndTaskImUsesAssetAsSession()
        {
            var asset = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
            var xml = $"""
                <llsd><array><map>
                <key>from_agent_id</key><uuid>00112233-4455-6677-8899-aabbccddeeff</uuid>
                <key>to_agent_id</key><uuid>ffeeddcc-bbaa-9988-7766-554433221100</uuid>
                <key>from_agent_name</key><string>Object</string>
                <key>message</key><string>Task message</string>
                <key>dialog</key><integer>19</integer>
                <key>timestamp</key><integer>5</integer>
                <key>transaction-id</key><uuid>00000000-0000-0000-0000-000000000000</uuid>
                <key>asset_id</key><uuid>{asset:D}</uuid>
                <key>region_id</key><uuid>bbbbbbbb-cccc-dddd-eeee-ffffffffffff</uuid>
                <key>local_x</key><real>1</real><key>local_y</key><real>2</real><key>local_z</key><real>3</real>
                <key>metadata</key><map><key>source</key><string>fixture</string></map>
                </map></array></llsd>
                """;
            using var http = CreateHttp(xml);
            var message = Assert.Single(await http.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken));
            Assert.Equal(asset, message.SessionId);
            Assert.Equal(new byte[] { 0 }, message.BinaryBucket.ToArray());
            Assert.Equal(1, message.BinaryBucketLength);
            Assert.True(message.Metadata is LlsdXml.Map);

            using var emptyMap = CreateHttp("<llsd><map></map></llsd>");
            Assert.Empty(await emptyMap.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task MalformedDocumentsAreRejected()
        {
            using var invalid = CreateHttp("<llsd><map><key>other</key><array></array></map></llsd>");
            await Assert.ThrowsAsync<GridException>(() => invalid.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken));

            using var missingField = CreateHttp("<llsd><array><map><key>from_agent_id</key><uuid>00112233-4455-6677-8899-aabbccddeeff</uuid></map></array></llsd>");
            var partial = Assert.Single(await missingField.GetOfflineMessagesAsync(TestGrants(), TestContext.Current.CancellationToken));
            Assert.Equal(new Guid("00112233-4455-6677-8899-aabbccddeeff"), partial.FromAgentId);
            Assert.Equal(Guid.Empty, partial.ToAgentId);
            Assert.Equal(string.Empty, partial.FromAgentName);
            Assert.Equal(0, partial.Dialog);

            using var noGrant = CreateHttp("<llsd><array></array></llsd>");
            await Assert.ThrowsAsync<GridException>(() => noGrant.GetOfflineMessagesAsync(EmptyGrants(), TestContext.Current.CancellationToken));
        }

        private static string MessageXml(string fromGroup)
        {
            return $"""
                <key>from_agent_id</key><uuid>00112233-4455-6677-8899-aabbccddeeff</uuid>
                <key>to_agent_id</key><uuid>ffeeddcc-bbaa-9988-7766-554433221100</uuid>
                <key>from_agent_name</key><string>Offline Sender</string>
                <key>message</key><string>Hello offline</string>
                <key>dialog</key><integer>3</integer>
                <key>timestamp</key><integer>77</integer>
                <key>from_group</key><string>{fromGroup}</string>
                <key>transaction-id</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                <key>asset_id</key><uuid>66666666-7777-8888-9999-aaaaaaaaaaaa</uuid>
                <key>region_id</key><uuid>bbbbbbbb-cccc-dddd-eeee-ffffffffffff</uuid>
                <key>position</key><array><real>10</real><real>20</real><real>30</real></array>
                <key>parent_estate_id</key><integer>1</integer>
                <key>offline</key><integer>1</integer>
                <key>binary_bucket</key><binary encoding="base64">AAAAAA==</binary>
                """;
        }

        private static GridHttp CreateHttp(string body)
        {
            return new GridHttp(new StubHttpHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("https://example.invalid/offline", request.RequestUri!.AbsoluteUri);
                return Task.FromResult(GridFixture.Ok(body));
            }));
        }

        private static RegionCapabilities TestGrants()
        {
            return ParsedGrants("https://example.invalid/offline");
        }

        private static RegionCapabilities EmptyGrants()
        {
            return ParsedGrants(null);
        }

        private static RegionCapabilities ParsedGrants(string? offlineEndpoint)
        {
            var grants = new Dictionary<string, Uri>(StringComparer.Ordinal);
            if (offlineEndpoint is not null)
            {
                grants["ReadOfflineMsgs"] = new Uri(offlineEndpoint);
            }

            return new RegionCapabilities(grants);
        }
    }
}

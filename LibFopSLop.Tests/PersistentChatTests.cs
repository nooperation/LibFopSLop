using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class PersistentChatTests
    {
        private static readonly Guid Peer = new("aaaa1111-2222-3333-4444-555566667777");
        private static readonly Guid Newest = new("22222222-2222-1111-8111-111111111111");
        private static readonly Guid Cursor = new("11111111-1111-1111-8111-111111111111");

        [Fact]
        public async Task PersistentChatUsesTheViewerConversationIdAndPagingContract()
        {
            var token = TestContext.Current.CancellationToken;
            var conversationId = GridHttp.DirectConversationId(GridFixture.Agent, Peer);
            Assert.Equal(GridHttp.DirectConversationId(Peer, GridFixture.Agent), conversationId);

            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["PersistentChatConversationsRequest"] = new("https://example.invalid/conversations"),
                ["PersistentChatHistoryRequest"] = new("https://example.invalid/history"),
            });
            using var http = new GridHttp(new StubHttpHandler(async (request, ct) =>
            {
                switch (request.RequestUri!.AbsolutePath)
                {
                    case "/conversations":
                        Assert.Equal(HttpMethod.Get, request.Method);
                        return GridFixture.Ok("<llsd><array>" +
                            $"<map><key>conversation_type</key><string>direct</string><key>conversation_id</key><string>{conversationId}</string>" +
                            $"<key>other_participant_id</key><string>{Peer:D}</string><key>last_msg_id</key><string>{Newest:D}</string></map>" +
                            "<map><key>conversation_type</key><string>group</string><key>conversation_id</key><string>group-1</string>" +
                            "<key>other_participant_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>last_msg_id</key><string>x</string></map>" +
                            "</array></llsd>");
                    case "/history":
                        Assert.Equal(HttpMethod.Post, request.Method);
                        var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                        Assert.Equal(conversationId, Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["conversation_id"]).Data);
                        Assert.Equal(GridHttp.PersistentChatPageSize, Assert.IsType<LlsdXml.Scalar<int>>(body.Entries["limit"]).Data);
                        Assert.Equal(Newest.ToString("D"), Assert.IsType<LlsdXml.Scalar<string>>(body.Entries["before_msg_id"]).Data);
                        return GridFixture.Ok("<llsd><map>" +
                            $"<key>conversation_id</key><string>{conversationId}</string><key>limit</key><integer>{GridHttp.PersistentChatPageSize}</integer>" +
                            $"<key>before_msg_id</key><string>{Newest:D}</string><key>messages</key><array>" +
                            $"<map><key>conversation_id</key><string>{conversationId}</string><key>msg_id</key><string>{Cursor:D}</string>" +
                            $"<key>from_id</key><string>{GridFixture.Agent:D}</string><key>from_name</key><string>Fixture Bot</string>" +
                            "<key>message</key><string>hello</string><key>dialog</key><integer>0</integer>" +
                            "<key>created_at</key><string>2026-11-28T00:06:52.339000</string></map>" +
                            "</array></map></llsd>");
                    default:
                        throw new Xunit.Sdk.XunitException("Unexpected request " + request.RequestUri.AbsolutePath);
                }
            }));

            var conversations = await http.GetPersistentChatConversationsAsync(grants, GridFixture.Agent, token);
            Assert.Equal(2, conversations.Count);
            var direct = conversations[0];
            Assert.Equal("direct", direct.ConversationType);
            Assert.Equal(conversationId, direct.ConversationId);
            Assert.Equal(Peer, direct.OtherParticipantId);
            Assert.Equal(Newest.ToString("D"), direct.LastMessageId);

            var page = await http.GetPersistentChatHistoryAsync(grants, GridFixture.Agent, Peer, Newest.ToString("D"), token);
            Assert.Equal(conversationId, page.ConversationId);
            Assert.Equal(GridHttp.PersistentChatPageSize, page.Limit);
            Assert.Equal(Newest.ToString("D"), page.BeforeMessageId);
            var message = Assert.Single(page.Messages);
            Assert.Equal(GridFixture.Agent, message.FromId);
            Assert.Equal("Fixture Bot", message.FromName);
            Assert.Equal("hello", message.Text);
            Assert.Equal(0, message.Dialog);
            Assert.Equal(Cursor.ToString("D"), page.NextCursor);
        }

        [Fact]
        public async Task PersisentChatRejectsAForeignConversationEcho()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["PersistentChatHistoryRequest"] = new("https://example.invalid/history"),
            });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>conversation_id</key><string>other_conversation</string><key>limit</key><integer>100</integer>" +
                "<key>messages</key><array /></map></llsd>"))));

            var error = await Assert.ThrowsAsync<GridException>(() =>
                http.GetPersistentChatHistoryAsync(grants, GridFixture.Agent, Peer, null, token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
        }

        [Fact]
        public async Task ConversationListLeavesOutSystemMessagesAndTheAccountItself()
        {
            var token = TestContext.Current.CancellationToken;
            string Row(Guid other) =>
                $"<map><key>conversation_type</key><string>direct</string><key>conversation_id</key><string>{GridHttp.DirectConversationId(GridFixture.Agent, other)}</string>" +
                $"<key>other_participant_id</key><string>{other:D}</string><key>last_msg_id</key><string>{Newest:D}</string></map>";
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["PersistentChatConversationsRequest"] = new("https://example.invalid/conversations"),
            });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><array>{Row(Guid.Empty)}{Row(GridFixture.Agent)}{Row(Peer)}</array></llsd>"))));

            var conversations = await http.GetPersistentChatConversationsAsync(grants, GridFixture.Agent, token);

            Assert.Equal(Peer, Assert.Single(conversations).OtherParticipantId);
        }

        [Fact]
        public void AMessageIdTellsItsTime()
        {
            // The example of RFC 9562, appendix A.1
            Assert.Equal(
                new DateTimeOffset(2022, 2, 22, 19, 22, 22, TimeSpan.Zero),
                GridHttp.TimeOfMessageId("c232ab00-9414-11ec-b3c8-9f6bdeced846"));
            Assert.Null(GridHttp.TimeOfMessageId("11111111-1111-4111-8111-111111111111"));
            Assert.Null(GridHttp.TimeOfMessageId(string.Empty));
        }

        [Theory]
        [InlineData("other")]
        [InlineData("direct")]
        [InlineData("v4")]
        [InlineData("duplicate")]
        public async Task PersistentChatConversationListRejectsViewerInvalidRows(string variant)
        {
            var token = TestContext.Current.CancellationToken;
            var conversationId = GridHttp.DirectConversationId(GridFixture.Agent, Peer);
            var type = variant == "other" ? "other" : "direct";
            var id = variant == "direct" ? "NotTheDerivedId" : conversationId;
            var last = variant == "v4" ? "11111111-1111-4111-8111-111111111111" : Newest.ToString("D");
            var row = $"<map><key>conversation_type</key><string>{type}</string><key>conversation_id</key><string>{id}</string>" +
                $"<key>other_participant_id</key><string>{Peer:D}</string><key>last_msg_id</key><string>{last}</string></map>";
            var rows = variant == "duplicate" ? row + row : row;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["PersistentChatConversationsRequest"] = new("https://example.invalid/conversations"),
            });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok($"<llsd><array>{rows}</array></llsd>"))));

            var error = await Assert.ThrowsAsync<GridException>(() =>
                http.GetPersistentChatConversationsAsync(grants, GridFixture.Agent, token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
        }

        [Theory]
        [InlineData("limit")]
        [InlineData("cursor")]
        [InlineData("version")]
        [InlineData("sender")]
        [InlineData("dialog")]
        [InlineData("date")]
        [InlineData("order")]
        public async Task PersistentChatHistoryRejectsViewerInvalidPages(string variant)
        {
            var token = TestContext.Current.CancellationToken;
            var conversationId = GridHttp.DirectConversationId(GridFixture.Agent, Peer);
            var limit = variant == "limit" ? 99 : 100;
            var messageId = variant == "version" ? "11111111-1111-4111-8111-111111111111" : Cursor.ToString("D");
            var sender = variant == "sender" ? new Guid("cccc1111-2222-3333-4444-555566667777").ToString("D") : GridFixture.Agent.ToString("D");
            var dialog = variant == "dialog" ? 1 : 0;
            var createdAt = variant == "date" ? "2026-02-30T00:00:00Z" : "2026-11-28T00:06:52.339000Z";

            string Row(string id) =>
                $"<map><key>conversation_id</key><string>{conversationId}</string><key>msg_id</key><string>{id}</string>" +
                $"<key>from_id</key><string>{sender}</string><key>from_name</key><string>Fixture Bot</string>" +
                $"<key>message</key><string>hello</string><key>dialog</key><integer>{dialog}</integer>" +
                $"<key>created_at</key><string>{createdAt}</string></map>";

            var rows = variant == "order"
                ? Row(Cursor.ToString("D")) + Row(Newest.ToString("D"))
                : Row(messageId);
            var cursorEcho = variant == "cursor"
                ? $"<key>before_msg_id</key><string>{Newest:D}</string>"
                : string.Empty;
            var grants = new RegionCapabilities(new Dictionary<string, Uri>
            {
                ["PersistentChatHistoryRequest"] = new("https://example.invalid/history"),
            });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>conversation_id</key><string>{conversationId}</string><key>limit</key><integer>{limit}</integer>" +
                $"{cursorEcho}<key>messages</key><array>{rows}</array></map></llsd>"))));

            var error = await Assert.ThrowsAsync<GridException>(() =>
                http.GetPersistentChatHistoryAsync(grants, GridFixture.Agent, Peer, null, token));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
        }
    }
}

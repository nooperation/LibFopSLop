using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    /// <summary>CreateTaskInventoryItem replies read like createInventoryItemCoro (llviewerobject.cpp:2928-2944).</summary>
    public sealed class TaskInventoryCreationReplyTests
    {
        private static readonly Guid ObjectId = Guid.Parse("52ab1538-b4d0-c721-4856-c1231418dbbf");

        private static CapabilityResponse Reply(string body, int status = 200) =>
            new(status, LlsdXml.MediaType, Encoding.UTF8.GetBytes(body));

        [Fact]
        public void NullItemIdIsAcceptedAsNoId()
        {
            // Live simulators (2026-12) answer success with a null item_id.
            var reply = Reply("<llsd><map><key>success</key><boolean>1</boolean><key>item_id</key><uuid /></map></llsd>");
            Assert.Null(ClientSession.ReadTaskInventoryCreation(reply, ObjectId, "Rejected"));
        }

        [Fact]
        public void ReturnedItemIdIsKept()
        {
            var reply = Reply("<llsd><map><key>success</key><integer>1</integer><key>item_id</key><uuid>12340000-0000-0000-0000-000000000001</uuid></map></llsd>");
            Assert.Equal(Guid.Parse("12340000-0000-0000-0000-000000000001"), ClientSession.ReadTaskInventoryCreation(reply, ObjectId, "Rejected"));
        }

        [Fact]
        public void MissingSuccessIsARejectionWithTheRawBody()
        {
            var error = Assert.Throws<ObjectException>(() => ClientSession.ReadTaskInventoryCreation(Reply("<llsd><map /></llsd>"), ObjectId, "Rejected"));
            Assert.Equal("Rejected", error.Code);
            Assert.StartsWith("HTTP 200: <llsd>", error.Detail);
        }

        [Fact]
        public void RejectionCarriesTheServerMessage()
        {
            var reply = Reply("<llsd><map><key>success</key><boolean>0</boolean><key>message</key><string>No permission</string></map></llsd>");
            var error = Assert.Throws<ObjectException>(() => ClientSession.ReadTaskInventoryCreation(reply, ObjectId, "Rejected"));
            Assert.Equal("No permission", error.Detail);
        }

        [Theory]
        [InlineData("New Script", "", true)]
        [InlineData("New Script 1", "", true)]
        [InlineData("New Script 12", "desc", true)]
        [InlineData("New Script copy", "", false)]
        [InlineData("New Script ", "", false)]
        [InlineData("New Scripts", "", false)]
        [InlineData("New Script", "other", false)]
        public void CreatedItemsMatchTheUniquifiedName(string actual, string storedDescription, bool expected)
        {
            var item = new InventoryItem(Guid.NewGuid(), Guid.Empty, actual, storedDescription, 10, 10, 0);
            Assert.Equal(expected, ClientSession.IsCreatedTaskItem(item, "New Script", "desc"));
        }

        [Theory]
        [InlineData("<boolean>1</boolean>", true)]
        [InlineData("<boolean>0</boolean>", false)]
        [InlineData("<integer>2</integer>", true)]
        [InlineData("<integer>0</integer>", false)]
        [InlineData("<real>0.5</real>", true)]
        [InlineData("<string>x</string>", true)]
        [InlineData("<string />", false)]
        public void SuccessFollowsLlsdAsBoolean(string value, bool expected)
        {
            var map = (LlsdXml.Map)LlsdXml.Read(System.Xml.Linq.XDocument.Parse($"<llsd><map><key>success</key>{value}</map></llsd>"));
            Assert.Equal(expected, ClientSession.LlsdAsBoolean(map.Entries["success"]));
        }
    }
}

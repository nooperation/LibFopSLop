using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SettingsSaveClearsTransferForNoTransAndRenamesBeforeUpload()
        {
            var itemId = s_managementItem;
            var oldAsset = Guid.NewGuid();
            var newAsset = Guid.NewGuid();
            var currentAsset = oldAsset;
            var currentName = "Old Name";
            var baseMask = uint.MaxValue;
            var ownerMask = uint.MaxValue;
            LlsdXml.Map? patch = null;
            byte[]? uploaded = null;
            await WithInventoryManagementClientAsync(async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == ManagementItemPath(itemId))
                {
                    if (request.Method == HttpMethod.Patch)
                    {
                        patch = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(
                            await request.Content!.ReadAsStringAsync(token))));
                        if (patch.Entries.GetValueOrDefault("name") is LlsdXml.Scalar<string> name)
                        {
                            currentName = name.Data;
                        }

                        var permissions = Assert.IsType<LlsdXml.Map>(patch.Entries["permissions"]);
                        baseMask = unchecked((uint)Assert.IsType<LlsdXml.Scalar<int>>(permissions.Entries["base_mask"]).Data);
                        ownerMask = unchecked((uint)Assert.IsType<LlsdXml.Scalar<int>>(permissions.Entries["owner_mask"]).Data);
                        return GridFixture.Ok("<llsd><map/></llsd>");
                    }

                    return SettingsItem(itemId, s_managementFolder, currentName, baseMask, ownerMask, currentAsset);
                }

                if (path == "/settings-agent")
                {
                    var metadata = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                    Assert.Equal(itemId, Guid.Parse(metadata.Descendants("uuid").Single().Value));
                    return GridFixture.Ok("<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/settings-uploader</uri></map></llsd>");
                }

                Assert.Equal("/settings-uploader", path);
                uploaded = await request.Content!.ReadAsByteArrayAsync(token);
                currentAsset = newAsset;
                return GridFixture.Ok($"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{newAsset:D}</uuid></map></llsd>");
            }, async (client, token) =>
            {
                var settings = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["type"] = new LlsdXml.Scalar<string>("sky"),
                    ["name"] = new LlsdXml.Scalar<string>("New|Name"),
                    ["flags"] = new LlsdXml.Scalar<int>(4),
                });
                Assert.Equal(newAsset, await client.Inventory.SaveSettingsAsync(itemId, settings, token));

                Assert.NotNull(patch);
                Assert.Equal("New Name", patch.Entries.GetValueOrDefault("name") is LlsdXml.Scalar<string> name ? name.Data : null);
                var permissions = Assert.IsType<LlsdXml.Map>(patch.Entries["permissions"]);
                var transfer = (uint)ObjectPermissionBits.Transfer;
                Assert.Equal(uint.MaxValue & ~transfer,
                    unchecked((uint)Assert.IsType<LlsdXml.Scalar<int>>(permissions.Entries["base_mask"]).Data));
                Assert.Equal(uint.MaxValue & ~transfer,
                    unchecked((uint)Assert.IsType<LlsdXml.Scalar<int>>(permissions.Entries["owner_mask"]).Data));
                Assert.NotNull(uploaded);
                var contents = SettingsCodec.Decode(uploaded);
                Assert.Equal("New Name", SettingsCodec.ReadName(contents));
                Assert.Equal(SettingsCodec.NoTransferFlag, SettingsCodec.ReadFlags(contents) & SettingsCodec.NoTransferFlag);
            }, settingsInventory: true);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SettingsSaveRequiresBothSettingsCapabilities(bool taskGranted)
        {
            await WithInventoryManagementClientAsync((_, _) =>
            {
                return Task.FromException<HttpResponseMessage>(new InvalidOperationException("No request should leave the process."));
            }, async (client, token) =>
            {
                var settings = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["type"] = new LlsdXml.Scalar<string>("sky"),
                    ["name"] = new LlsdXml.Scalar<string>("Fixture"),
                });
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.Inventory.SaveSettingsAsync(s_managementItem, settings, token));
                Assert.Equal("SettingsInventoryUnsupported", error.Message);
            }, settingsInventory: taskGranted, settingsTaskGranted: false);
        }

        [Fact]
        public async Task TaskSettingsSaveRequiresBothSettingsCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var itemId = new Guid("12340000-0000-0000-0000-000000000005");
            grid.TaskInventoryHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>inventory_serial</key><integer>1</integer><key>contents</key><array>{TaskSettingsItem(itemId)}</array></map></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 104,
                    ObjectFull(43, s_objectId, new Vector3(120, 130, 25), ObjectFlags.CanModify));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                var settings = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["type"] = new LlsdXml.Scalar<string>("sky"),
                    ["name"] = new LlsdXml.Scalar<string>("Fixture"),
                });
                var error = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => client.Objects.SaveSettingsAsync(s_objectId, itemId, settings, token));
                Assert.Equal("SettingsInventoryUnsupported", error.Message);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static HttpResponseMessage SettingsItem(Guid id, Guid parent, string name, uint baseMask, uint ownerMask, Guid asset)
        {
            return GridFixture.Ok($"""
                <llsd><map><key>item_id</key><uuid>{id:D}</uuid><key>parent_id</key><uuid>{parent:D}</uuid>
                <key>name</key><string>{name}</string><key>desc</key><string>Description</string>
                <key>type</key><string>settings</string><key>inv_type</key><string>settings</string>
                <key>asset_id</key><uuid>{asset:D}</uuid>
                <key>permissions</key><map><key>creator_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid><key>group_id</key><uuid>{Guid.Empty:D}</uuid>
                <key>base_mask</key><integer>{unchecked((int)baseMask)}</integer>
                <key>owner_mask</key><integer>{unchecked((int)ownerMask)}</integer>
                <key>group_mask</key><integer>0</integer><key>everyone_mask</key><integer>0</integer>
                <key>next_owner_mask</key><integer>532480</integer></map></map></llsd>
                """);
        }

        private static string TaskSettingsItem(Guid itemId)
        {
            return $"""
                <map><key>item_id</key><uuid>{itemId:D}</uuid><key>parent_id</key><uuid>{s_objectId:D}</uuid>
                <key>name</key><string>Settings</string><key>desc</key><string>Description</string>
                <key>type</key><string>settings</string><key>inv_type</key><string>settings</string>
                <key>flags</key><integer>0</integer><key>asset_id</key><uuid>{Guid.NewGuid():D}</uuid>
                <key>permissions</key><map><key>owner_id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>owner_mask</key><integer>2147483647</integer><key>next_owner_mask</key><integer>532480</integer></map></map>
                """;
        }
    }
}

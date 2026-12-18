using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed class LlsdEventAdapterTests
    {
        [Fact]
        public void ParcelPropertiesLlsdReadsBinaryU32Fields()
        {
            // The grid sends U32 message fields as 4-byte big-endian binary (ll_U32_from_sd): 0x00008001 is
            // PF_ALLOW_FLY | PF_SOUND_LOCAL. Reading it as 0 made every parcel no-fly and never sound-local.
            var body = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map><key>ParcelData</key><array><map>
                <key>RequestResult</key><integer>0</integer><key>SequenceID</key><integer>0</integer>
                <key>LocalID</key><integer>3</integer><key>ParcelFlags</key><binary>AACAAQ==</binary>
                <key>AuctionID</key><binary>AAAAEA==</binary><key>Name</key><string>Binary parcel</string>
                </map></array></map></llsd>
                """));

            Assert.True(SimMessages.TryReadParcelPropertiesLlsd(body, out var parcel));
            Assert.Equal(0x8001u, parcel.ParcelFlags);
            Assert.True(parcel.AllowsFly);
            Assert.True(parcel.SoundLocal);
            Assert.Equal(16u, parcel.AuctionId);
        }

        [Fact]
        public void ParcelPropertiesLlsdReadsTemplateBlocksAndEqExtras()
        {
            var body = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map><key>ParcelData</key><array><map>
                <key>RequestResult</key><integer>0</integer><key>SequenceID</key><integer>7</integer>
                <key>LocalID</key><integer>42</integer><key>OwnerID</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                <key>ParcelFlags</key><integer>9</integer><key>Name</key><string>Fixture parcel</string>
                <key>Desc</key><string>Description</string><key>MusicURL</key><string>https://music.invalid/</string>
                <key>MediaURL</key><string>https://media.invalid/</string>
                <key>AABBMin</key><array><real>1</real><real>2</real><real>3</real></array>
                <key>AABBMax</key><array><real>4</real><real>5</real><real>6</real></array>
                <key>Bitmap</key><binary>AQIDBA==</binary><key>Area</key><integer>512</integer>
                <key>ParcelPrimBonus</key><real>1.5</real><key>SeeAVs</key><boolean>true</boolean>
                <key>AnyAVSounds</key><boolean>false</boolean><key>GroupAVSounds</key><boolean>true</boolean>
                </map></array>
                <key>RegionAllowAccessBlock</key><array><map><key>RegionAllowAccessOverride</key><boolean>true</boolean></map></array>
                <key>ParcelEnvironmentBlock</key><array><map><key>ParcelEnvironmentVersion</key><integer>3</integer>
                <key>RegionAllowEnvironmentOverride</key><boolean>true</boolean></map></array>
                <key>MediaData</key><array><map><key>MediaDesc</key><string>EQ media</string>
                <key>MediaType</key><string>text/html</string><key>MediaWidth</key><integer>640</integer>
                <key>MediaHeight</key><integer>480</integer><key>MediaLoop</key><integer>1</integer></map></array>
                <key>MediaLinkSharing</key><array><map><key>MediaCurrentURL</key><string>https://media.invalid/current</string>
                <key>MediaAllowNavigate</key><integer>1</integer><key>MediaPreventCameraZoom</key><integer>0</integer>
                <key>MediaURLTimeout</key><real>30.5</real></map></array>
                </map></llsd>
                """));

            Assert.True(SimMessages.TryReadParcelPropertiesLlsd(body, out var parcel));
            Assert.Equal(7, parcel.SequenceId);
            Assert.Equal(42, parcel.LocalId);
            Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), parcel.OwnerId);
            Assert.Equal(9u, parcel.ParcelFlags);
            Assert.Equal("Fixture parcel", parcel.Name);
            Assert.Equal("https://media.invalid/", parcel.MediaUrl);
            Assert.Equal(new Vector3(1, 2, 3), parcel.AabbMin);
            Assert.Equal(new Vector3(4, 5, 6), parcel.AabbMax);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, parcel.Bitmap);
            Assert.Equal(512, parcel.Area);
            Assert.Equal(1.5f, parcel.PrimBonus);
            Assert.True(parcel.AllowAccessOverride);
            Assert.Equal(3, parcel.ParcelEnvironmentVersion);
            Assert.True(parcel.RegionAllowEnvironmentOverride);
            Assert.Equal("EQ media", parcel.MediaDescription);
            Assert.Equal("text/html", parcel.MediaType);
            Assert.Equal(1, parcel.MediaLoop);
            Assert.Equal((640, 480), (parcel.MediaWidth, parcel.MediaHeight));
            Assert.Equal("https://media.invalid/current", parcel.MediaCurrentUrl);
            Assert.Equal(true, parcel.MediaAllowNavigate);
            Assert.Equal(false, parcel.MediaPreventCameraZoom);
            Assert.Equal(30.5f, parcel.MediaUrlTimeout);
            Assert.True(parcel.HasNewParcelLimitData);
            Assert.Equal((true, false, true), (parcel.SeeAvs, parcel.AllowAnyAvSounds, parcel.AllowGroupAvSounds));
        }

        [Fact]
        public void ParcelPropertiesWithoutMediaDataUsesLegacyDefaults()
        {
            var body = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map><key>ParcelData</key><array><map>
                <key>RequestResult</key><integer>0</integer><key>SequenceID</key><integer>1</integer>
                <key>LocalID</key><integer>5</integer><key>Name</key><string>No media</string>
                <key>SeeAVs</key><boolean>true</boolean>
                </map></array></map></llsd>
                """));
            Assert.True(SimMessages.TryReadParcelPropertiesLlsd(body, out var parcel));
            // processParcelProperties defaults both overrides to true when the blocks are absent.
            Assert.True(parcel.AllowAccessOverride);
            Assert.True(parcel.RegionAllowEnvironmentOverride);
            Assert.Equal(SimMessages.LegacyParcelMediaType, parcel.MediaType);
            Assert.Equal(SimMessages.LegacyParcelMediaDescription, parcel.MediaDescription);
            Assert.Equal(1, parcel.MediaLoop);
            Assert.Null(parcel.MediaCurrentUrl);
            Assert.False(parcel.HasNewParcelLimitData);
            Assert.Null(parcel.SeeAvs);
            Assert.Null(parcel.AllowAnyAvSounds);
            Assert.Null(parcel.AllowGroupAvSounds);
        }

        [Fact]
        public void LandStatAndPlacesLlsdReadTemplateRows()
        {
            var land = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map><key>RequestData</key><array><map>
                <key>ReportType</key><integer>1</integer><key>RequestFlags</key><integer>2</integer>
                <key>TotalObjectCount</key><integer>3</integer></map></array>
                <key>ReportData</key><array><map>
                <key>TaskLocalID</key><integer>10</integer>
                <key>TaskID</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                <key>LocationX</key><real>1</real><key>LocationY</key><real>2</real><key>LocationZ</key><real>3</real>
                <key>Score</key><real>0.5</real><key>TaskName</key><string>Object</string>
                <key>OwnerName</key><string>Owner</string></map></array>
                <key>DataExtended</key><array><map>
                <key>TimeStamp</key><integer>1700000000</integer><key>MonoScore</key><real>0.25</real>
                <key>PublicURLs</key><integer>1</integer><key>ParcelName</key><string>Sandbox parcel</string>
                <key>Size</key><real>12.5</real></map></array></map></llsd>
                """));
            Assert.True(SimMessages.TryReadLandStatReplyLlsd(land, out var report));
            Assert.Equal((1u, 2u, 3u), (report.ReportType, report.RequestFlags, report.TotalObjectCount));
            var row = Assert.Single(report.Rows);
            Assert.Equal((10u, 0.5f, "Object", "Owner"), (row.TaskLocalId, row.Score, row.TaskName, row.OwnerName));
            Assert.Equal((1_700_000_000u, 0.25f, 1, "Sandbox parcel", 12.5f), (row.MostRecentTimeStamp, row.MonoScore, row.PublicUrls, row.ParcelName, row.ScriptSize));

            var places = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map>
                <key>AgentData</key><array><map><key>AgentID</key><uuid>aaaaaaaa-1111-2222-3333-444444444444</uuid>
                <key>QueryID</key><uuid>bbbbbbbb-1111-2222-3333-444444444444</uuid></map></array>
                <key>TransactionData</key><array><map><key>TransactionID</key><uuid>cccccccc-1111-2222-3333-444444444444</uuid></map></array>
                <key>QueryData</key><array><map>
                <key>OwnerID</key><uuid>dddddddd-1111-2222-3333-444444444444</uuid>
                <key>Name</key><string>Place</string><key>Desc</key><string>Description</string>
                <key>ActualArea</key><integer>1024</integer><key>BillableArea</key><integer>1024</integer>
                <key>Flags</key><integer>1</integer><key>GlobalX</key><real>1000</real>
                <key>GlobalY</key><real>2000</real><key>GlobalZ</key><real>30</real>
                <key>SimName</key><string>Sandbox</string>
                <key>SnapshotID</key><uuid>eeeeeeee-1111-2222-3333-444444444444</uuid>
                <key>Dwell</key><real>4.5</real><key>Price</key><integer>10</integer></map></array></map></llsd>
                """));
            Assert.True(SimMessages.TryReadPlacesReplyLlsd(places, out var reply));
            Assert.Equal(Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444"), reply.QueryId);
            var place = Assert.Single(reply.Rows);
            Assert.Equal(("Place", "Sandbox", 4.5f), (place.Name, place.SimName, place.Dwell));
        }

        [Fact]
        public void ParcelObjectOwnersLlsdReadsDataExtendedTimestamps()
        {
            var owners = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map>
                <key>Data</key><array>
                <map><key>OwnerID</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                <key>IsGroupOwned</key><boolean>false</boolean><key>Count</key><integer>5</integer>
                <key>OnlineStatus</key><boolean>true</boolean></map>
                <map><key>OwnerID</key><uuid>22222222-3333-4444-5555-666666666666</uuid>
                <key>IsGroupOwned</key><boolean>true</boolean><key>Count</key><integer>2</integer>
                <key>OnlineStatus</key><boolean>false</boolean></map>
                </array>
                <key>DataExtended</key><array>
                <map><key>TimeStamp</key><integer>1700000001</integer></map>
                <map><key>TimeStamp</key><integer>1700000002</integer></map>
                </array>
                </map></llsd>
                """));
            Assert.True(SimMessages.TryReadParcelObjectOwnersLlsd(owners, out var rows));
            Assert.Equal(2, rows.Count);
            Assert.Equal((1_700_000_001u, 5, true), (rows[0].MostRecentTimeStamp, rows[0].Count, rows[0].Online));
            Assert.Equal((1_700_000_002u, 2, true), (rows[1].MostRecentTimeStamp, rows[1].Count, rows[1].IsGroupOwned));
        }

        [Fact]
        public void TeleportFinishCrossedRegionAndEnableSimulatorLlsdReadEndpoints()
        {
            var finish = LlsdXml.Read(System.Xml.Linq.XDocument.Parse($"""
                <llsd><map><key>Info</key><array><map>
                <key>AgentID</key><uuid>{GridFixture.Agent:D}</uuid><key>LocationID</key><integer>1</integer>
                <key>SimIP</key><binary>fwAAAQ==</binary><key>SimPort</key><integer>9000</integer>
                <key>RegionHandle</key><binary>AQAAAAAAAAA=</binary>
                <key>SeedCapability</key><string>https://example.invalid/seed</string>
                <key>SimAccess</key><integer>2</integer><key>TeleportFlags</key><integer>16</integer>
                </map></array></map></llsd>
                """));
            Assert.True(SimMessages.TryReadTeleportFinishLlsd(finish, out var teleport));
            Assert.Equal(GridFixture.Agent, teleport.AgentId);
            Assert.Equal(2, teleport.SimAccess);
            Assert.Equal(16u, teleport.TeleportFlags);
            Assert.Equal(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("127.0.0.1"), 9000), teleport.Simulator.EndPoint);
            Assert.Equal(0x0100000000000000UL, teleport.Simulator.RegionHandle);

            var enable = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map><key>SimulatorInfo</key><array><map>
                <key>Handle</key><binary>AQAAAAAAAAA=</binary>
                <key>IP</key><binary>fwAAAQ==</binary><key>Port</key><integer>9001</integer>
                </map></array></map></llsd>
                """));
            Assert.True(SimMessages.TryReadEnableSimulatorLlsd(enable, out var simulator));
            Assert.Equal(9001, simulator.EndPoint.Port);
            Assert.Equal(0x0100000000000000UL, simulator.RegionHandle);
        }

        [Fact]
        public void EstablishAgentCommunicationReadsSeedAndHostPortString()
        {
            var body = LlsdXml.Read(System.Xml.Linq.XDocument.Parse($"""
                <llsd><map>
                <key>agent-id</key><uuid>{GridFixture.Agent:D}</uuid>
                <key>seed-capability</key><string>https://simhost.example:12043/cap/abc</string>
                <key>sim-ip-and-port</key><string>203.0.113.7:13010</string>
                </map></llsd>
                """));
            Assert.True(SimMessages.TryReadEstablishAgentCommunicationLlsd(body, out var message));
            Assert.Equal(GridFixture.Agent, message.AgentId);
            Assert.Equal("https://simhost.example:12043/cap/abc", message.SeedCapability.AbsoluteUri);
            Assert.Equal(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("203.0.113.7"), 13010), message.EndPoint);

            var missingPort = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("""
                <llsd><map>
                <key>agent-id</key><uuid>11111111-2222-3333-4444-555555555555</uuid>
                <key>seed-capability</key><string>https://simhost.example/cap/abc</string>
                <key>sim-ip-and-port</key><string>203.0.113.7</string>
                </map></llsd>
                """));
            Assert.False(SimMessages.TryReadEstablishAgentCommunicationLlsd(missingPort, out _));
        }
    }
}

using System.Numerics;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed class LandScriptResourcesTests
    {
        [Fact]
        public void SummaryAndDetailsParseLikeTheScriptInfoFloater()
        {
            var summary = LlsdXml.Read(XDocument.Parse("""
                <llsd><map><key>summary</key><map>
                  <key>used</key><array>
                    <map><key>type</key><string>urls</string><key>amount</key><integer>3</integer></map>
                    <map><key>type</key><string>memory</string><key>amount</key><integer>131072</integer></map>
                  </array>
                  <key>available</key><array>
                    <map><key>type</key><string>urls</string><key>amount</key><integer>50</integer></map>
                    <map><key>type</key><string>memory</string><key>amount</key><integer>0</integer></map>
                  </array>
                </map></map></llsd>
                """));
            var owner = Guid.NewGuid();
            var objectId = Guid.NewGuid();
            var details = LlsdXml.Read(XDocument.Parse($"""
                <llsd><map><key>parcels</key><array>
                  <map><key>name</key><string>Welcome</string><key>local_id</key><integer>7</integer>
                    <key>objects</key><array>
                      <map><key>id</key><uuid>{objectId}</uuid><key>name</key><string>Sign</string>
                        <key>owner_id</key><uuid>{owner}</uuid><key>is_group_owned</key><boolean>true</boolean>
                        <key>location</key><array><real>10.5</real><real>20</real><real>30.25</real></array>
                        <key>resources</key><map><key>memory</key><integer>65536</integer><key>urls</key><integer>1</integer></map>
                      </map>
                      <map><key>id</key><uuid>{Guid.NewGuid()}</uuid><key>name</key><string>Plain</string>
                        <key>owner_id</key><uuid>{owner}</uuid><key>owner_name</key><string>someone.resident</string>
                        <key>resources</key><map/>
                      </map>
                    </array>
                  </map>
                </array></map></llsd>
                """));

            var result = ClientSession.ParseLandScriptResources(Guid.NewGuid(), summary, details);

            Assert.Equal((131072L, 0L, 3, 50), (result.MemoryUsedBytes!.Value, result.MemoryAvailableBytes!.Value, result.UrlsUsed!.Value, result.UrlsAvailable!.Value));
            var parcel = Assert.Single(result.Parcels!);
            Assert.Equal(("Welcome", 7), (parcel.Name, parcel.LocalId!.Value));
            Assert.Equal(2, parcel.Objects.Count);
            var sign = parcel.Objects[0];
            Assert.Equal((objectId, "Sign", owner, true, 65536L, 1), (sign.Id, sign.Name, sign.OwnerId, sign.GroupOwned, sign.MemoryBytes, sign.UrlCount));
            Assert.Null(sign.OwnerName);
            Assert.Equal(new Vector3(10.5f, 20f, 30.25f), sign.Location);
            var plain = parcel.Objects[1];
            Assert.Equal(("someone.resident", 0L, 0, false), (plain.OwnerName, plain.MemoryBytes, plain.UrlCount, plain.GroupOwned));
            Assert.Null(plain.Location);
        }

        [Fact]
        public void MissingDocumentsLeaveNullTotalsAndRows()
        {
            var result = ClientSession.ParseLandScriptResources(Guid.NewGuid(), null, null);
            Assert.Null(result.MemoryUsedBytes);
            Assert.Null(result.UrlsAvailable);
            Assert.Null(result.Parcels);
        }
    }
}

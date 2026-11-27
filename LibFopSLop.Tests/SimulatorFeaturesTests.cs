using System.Xml.Linq;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class SimulatorFeaturesTests
    {
        [Fact]
        public void MissingFieldsUseViewerDefaults()
        {
            var features = Read("<llsd><map/></llsd>");
            Assert.False(features.MeshUploadEnabled);
            Assert.False(features.AvatarHoverHeightEnabled);
            Assert.Equal(1024, features.MaxTextureResolution);
            Assert.Equal(1f, features.RenderMaterialsRequestsPerSecond);
            Assert.Equal(50, features.MaxMaterialsPerTransaction);
            Assert.Null(features.HostName);
            Assert.Null(features.VoiceServerType);
            Assert.False(features.PhysicsShapeTypesReported);
            Assert.Empty(features.PhysicsShapeTypes);
        }

        [Fact]
        public void PhysicsShapeTypesAcceptMapAndArrayForms()
        {
            var map = Read("""
                <llsd><map><key>PhysicsShapeTypes</key><map>
                <key>Prim</key><boolean>true</boolean><key>Convex</key><boolean>false</boolean><key>None</key><integer>1</integer>
                </map></map></llsd>
                """);
            Assert.True(map.PhysicsShapeTypesReported);
            Assert.Contains("Prim", map.PhysicsShapeTypes);
            Assert.Contains("None", map.PhysicsShapeTypes);
            Assert.DoesNotContain("Convex", map.PhysicsShapeTypes);
            Assert.True(map.SupportsPhysicsShapeType("prim"));
            Assert.False(map.SupportsPhysicsShapeType("convex"));

            var array = Read("""
                <llsd><map><key>PhysicsShapeTypes</key><array><string>Prim</string><string>ConvexHull</string></array></map></llsd>
                """);
            Assert.True(array.PhysicsShapeTypesReported);
            Assert.True(array.SupportsPhysicsShapeType("ConvexHull"));
        }

        [Fact]
        public void ZeroMaterialRateAndNonPositiveTextureResolutionUseDefaults()
        {
            var features = Read("""
                <llsd><map><key>RenderMaterialsCapability</key><real>0</real>
                <key>MaxTextureResolution</key><integer>0</integer>
                <key>MaxMaterialsPerTransaction</key><integer>0</integer></map></llsd>
                """);
            Assert.Equal(1f, features.RenderMaterialsRequestsPerSecond);
            Assert.Equal(1024, features.MaxTextureResolution);
            Assert.Equal(50, features.MaxMaterialsPerTransaction);
        }

        [Fact]
        public void NonMapDocumentIsRejected()
        {
            var error = Assert.Throws<GridException>(() => Read("<llsd><array/></llsd>"));
            Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
        }

        private static SimulatorFeatures Read(string xml)
        {
            return SimulatorFeatures.Read(LlsdXml.Read(XDocument.Parse(xml)));
        }
    }
}

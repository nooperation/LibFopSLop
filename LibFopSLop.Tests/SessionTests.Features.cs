using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private const string FeatureDocument = """
            <llsd><map>
            <key>MeshUploadEnabled</key><boolean>true</boolean>
            <key>BakesOnMeshEnabled</key><boolean>true</boolean>
            <key>DynamicPathfindingEnabled</key><boolean>false</boolean>
            <key>AvatarHoverHeightEnabled</key><boolean>true</boolean>
            <key>GroupChatPostLinksEnabled</key><boolean>true</boolean>
            <key>GameControlEnabled</key><boolean>false</boolean>
            <key>PBRTerrainEnabled</key><boolean>true</boolean>
            <key>PBRTerrainTransformsEnabled</key><boolean>true</boolean>
            <key>PBRMaterialSwatchEnabled</key><boolean>false</boolean>
            <key>GLTFEnabled</key><boolean>true</boolean>
            <key>MaxTextureResolution</key><integer>2048</integer>
            <key>RenderMaterialsCapability</key><real>4</real>
            <key>MaxMaterialsPerTransaction</key><integer>25</integer>
            <key>HostName</key><string>sim.example.invalid</string>
            <key>VoiceServerType</key><string>webrtc</string>
            <key>LSLSyntaxId</key><uuid>11112222-3333-4444-5555-666677778888</uuid>
            <key>LuaScriptsEnabled</key><boolean>true</boolean>
            <key>AnimatedObjects</key><map><key>AnimatedObjectMaxTris</key><integer>500000</integer></map>
            <key>PhysicsShapeTypes</key><map>
            <key>Prim</key><boolean>true</boolean><key>Convex</key><boolean>true</boolean><key>None</key><boolean>true</boolean>
            </map>
            </map></llsd>
            """;

        [Fact]
        public async Task RegionFeaturesAreFetchedParsedAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.SimulatorFeaturesHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/sim-features", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok(FeatureDocument));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var received = client.Subscribe<SimulatorFeaturesReceivedEvent>();
            await using var featureReader = received.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                await grid.ConnectAsync(client, token);
                var features = await client.Features.GetAsync(token);
                Assert.True(features.MeshUploadEnabled);
                Assert.True(features.BakesOnMeshEnabled);
                Assert.False(features.DynamicPathfindingEnabled);
                Assert.True(features.AvatarHoverHeightEnabled);
                Assert.True(features.PbrTerrainEnabled);
                Assert.True(features.GltfEnabled);
                Assert.Equal(2048, features.MaxTextureResolution);
                Assert.Equal(4f, features.RenderMaterialsRequestsPerSecond);
                Assert.Equal(25, features.MaxMaterialsPerTransaction);
                Assert.Equal("sim.example.invalid", features.HostName);
                Assert.Equal("webrtc", features.VoiceServerType);
                Assert.Equal(Guid.Parse("11112222-3333-4444-5555-666677778888"), features.LslSyntaxId);
                Assert.True(features.LuaScriptsEnabled);
                Assert.Equal(500000, features.AnimatedObjectMaxTris);
                Assert.True(features.PhysicsShapeTypesReported);
                Assert.True(features.SupportsPhysicsShapeType("convex"));
                Assert.Same(features, client.Features.Current);
                Assert.True(await featureReader.MoveNextAsync());
                Assert.Equal(features, featureReader.Current.Features);
                Assert.Equal(new AvatarHoverInitializationEvent(true), await ExpectEventAsync<AvatarHoverInitializationEvent>(events, _ => true));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionFeaturesAreUnavailableWhenNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var unavailable = client.Subscribe<SimulatorFeaturesUnavailableEvent>();
            await using var reader = unavailable.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() => client.Features.GetAsync(token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
                Assert.Null(client.Features.Current);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal("SimulatorFeaturesNotGranted", reader.Current.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionFeaturesRejectMalformedDocumentsWithoutRetrying()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.SimulatorFeaturesHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><array/></llsd>"));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var unavailable = client.Subscribe<SimulatorFeaturesUnavailableEvent>();
            await using var reader = unavailable.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() => client.Features.GetAsync(token));
                Assert.Equal(GridErrorCode.InvalidCapabilityResponse, error.Code);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal("InvalidCapabilityResponse", reader.Current.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionFeaturesDisableHoverHeightInitialization()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.SimulatorFeaturesHandler = (_, _) => Task.FromResult(GridFixture.Ok("""
                <llsd><map><key>AvatarHoverHeightEnabled</key><boolean>false</boolean></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                await grid.ConnectAsync(client, token);
                var outcome = await ExpectEventAsync<AvatarHoverInitializationEvent>(events, _ => true);
                Assert.Equal(new AvatarHoverInitializationEvent(false, "AvatarHoverHeightDisabledByRegion"), outcome);
                Assert.Equal(0, grid.PreferencePosts);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionFeaturesRejectUnsupportedConvexPhysicsBeforeSending()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ObjectPhysicsHandler = (_, _) => Task.FromResult(GridFixture.Ok("<llsd><map/></llsd>"));
            grid.SimulatorFeaturesHandler = (_, _) => Task.FromResult(GridFixture.Ok("""
                <llsd><map><key>PhysicsShapeTypes</key><map><key>Prim</key><boolean>true</boolean><key>None</key><boolean>true</boolean></map></map></llsd>
                """));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                _ = await client.Features.GetAsync(token);
                var error = await Assert.ThrowsAsync<ObjectException>(() =>
                    client.Objects.SetPhysicsAsync(s_objectId, new ObjectPhysicsChange(ShapeType: ObjectPhysicsShapeType.ConvexHull), token));
                Assert.Equal("ObjectPhysicsShapeUnsupportedByRegion", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}

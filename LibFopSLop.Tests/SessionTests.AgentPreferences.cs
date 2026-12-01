using System.Numerics;
using System.Threading.Channels;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task SavedAgentPreferencesArePostedOnRegionEntryAndNotRepeatedAfterSuccess()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var store = new MemoryAgentPreferencesStore();
            var saved = new AgentPreferences(1.5f,
                ObjectPermissionBits.Copy | ObjectPermissionBits.Move | ObjectPermissionBits.Modify,
                ObjectPermissionBits.Copy, ObjectPermissionBits.Move | ObjectPermissionBits.Transfer);
            store.Values[GridFixture.Agent] = saved;
            var posted = Channel.CreateUnbounded<LlsdXml.Map>();
            grid.PreferencesHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                await posted.Writer.WriteAsync(body, ct);
                return GridFixture.Ok(string.Empty);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false, agentPreferencesStore: store);

            try
            {
                using var permissions = client.Subscribe<DefaultObjectPermissionsUpdatedEvent>();
                await using var permissionReader = permissions.ReadAllAsync(token).GetAsyncEnumerator(token);
                await grid.ConnectAsync(client, token);

                var first = await posted.Reader.ReadAsync(token);
                var second = await posted.Reader.ReadAsync(token);
                var perms = first.Entries.ContainsKey("default_object_perm_masks") ? first : second;
                var hover = ReferenceEquals(perms, first) ? second : first;
                Assert.Equal(1.5, Assert.IsType<LlsdXml.Scalar<double>>(hover.Entries["hover_height"]).Data);
                var masks = Assert.IsType<LlsdXml.Map>(perms.Entries["default_object_perm_masks"]);
                Assert.Equal((int)saved.DefaultGroup,
                    Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["Group"]).Data);
                Assert.Equal((int)saved.DefaultEveryone,
                    Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["Everyone"]).Data);
                Assert.Equal((int)saved.DefaultNextOwner,
                    Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["NextOwner"]).Data);
                Assert.Equal(1.5f, client.Agent.HoverHeight);
                await ExpectEventAsync<DefaultObjectPermissionsUpdatedEvent>(permissionReader, _ => true);
                Assert.Equal(1, store.Loads);

                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                using var entered = client.Subscribe<RegionEnteredEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);
                await using var enteredReader = entered.ReadAllAsync(token).GetAsyncEnumerator(token);
                grid.Simulator.Send(MessageId.CrossedRegion, 105,
                    CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, Vector3.Zero), PacketFlags.Reliable);
                await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Prefs Isle", 0));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);
                await ExpectEventAsync<RegionEnteredEvent>(enteredReader, item => item.RegionHandle == NeighborHandle);

                // The viewer re-sends hover height per region but LLFloaterPermsDefault::setCapSent keeps the accepted
                // default masks from being posted again in the same process.
                var afterPromotion = await posted.Reader.ReadAsync(token);
                Assert.True(afterPromotion.Entries.ContainsKey("hover_height"));
                Assert.Equal(1.5, Assert.IsType<LlsdXml.Scalar<double>>(afterPromotion.Entries["hover_height"]).Data);
                Assert.False(afterPromotion.Entries.ContainsKey("default_object_perm_masks"));
                Assert.Equal(2, store.Loads);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AgentPreferenceChangesAreClampedSavedAndReloadedByAFreshSession()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var store = new MemoryAgentPreferencesStore();
            store.Values[GridFixture.Agent] = AgentPreferences.ViewerDefaults;
            var nextOwner = ObjectPermissionBits.Copy | ObjectPermissionBits.Move | ObjectPermissionBits.Transfer;
            var group = ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Move;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var posted = Channel.CreateUnbounded<LlsdXml.Map>();
            grid.PreferencesHandler = async (request, ct) =>
            {
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                await posted.Writer.WriteAsync(body, ct);
                return GridFixture.Ok(string.Empty);
            };
            await using (var client = grid.CreateClient(enableDisplayNames: false, agentPreferencesStore: store))
            {
                try
                {
                    await grid.ConnectAsync(client, token);
                    _ = await posted.Reader.ReadAsync(token);
                    _ = await posted.Reader.ReadAsync(token);

                    await client.Agent.SetHoverHeightAsync(5f, token);
                    var hover = await posted.Reader.ReadAsync(token);
                    Assert.Equal(3.0, Assert.IsType<LlsdXml.Scalar<double>>(hover.Entries["hover_height"]).Data);
                    Assert.Equal(3f, client.Agent.HoverHeight);

                    await client.Agent.SetDefaultObjectPermissionsAsync(group, ObjectPermissionBits.Copy,
                        nextOwner, token);
                    var masks = Assert.IsType<LlsdXml.Map>(
                        Assert.IsType<LlsdXml.Map>((await posted.Reader.ReadAsync(token)).Entries["default_object_perm_masks"]));
                    Assert.Equal((int)group, Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["Group"]).Data);
                    Assert.Equal((int)nextOwner, Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["NextOwner"]).Data);

                    Assert.Equal(new AgentPreferences(3f, group, ObjectPermissionBits.Copy, nextOwner),
                        store.Values[GridFixture.Agent]);
                    Assert.True(store.Saves >= 2);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }

            using var reloadGrid = new NameGrid(GridFixture.Agent, "fixturebot");
            var reloaded = Channel.CreateUnbounded<LlsdXml.Map>();
            reloadGrid.PreferencesHandler = async (request, ct) =>
            {
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                await reloaded.Writer.WriteAsync(body, ct);
                return GridFixture.Ok(string.Empty);
            };
            await using var reloadClient = reloadGrid.CreateClient(enableDisplayNames: false,
                agentPreferencesStore: store);
            try
            {
                await reloadGrid.ConnectAsync(reloadClient, token);
                var first = await reloaded.Reader.ReadAsync(token);
                var second = await reloaded.Reader.ReadAsync(token);
                var perms = first.Entries.ContainsKey("default_object_perm_masks") ? first : second;
                var hover = ReferenceEquals(perms, first) ? second : first;
                Assert.Equal(3.0, Assert.IsType<LlsdXml.Scalar<double>>(hover.Entries["hover_height"]).Data);
                var masks = Assert.IsType<LlsdXml.Map>(perms.Entries["default_object_perm_masks"]);
                Assert.Equal((int)nextOwner, Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["NextOwner"]).Data);
                Assert.Equal(3f, reloadClient.Agent.HoverHeight);
            }
            finally
            {
                reloadGrid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EmptyAgentPreferencesStorePostsTheViewerDefaultsOnce()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var posted = Channel.CreateUnbounded<LlsdXml.Map>();
            grid.PreferencesHandler = async (request, ct) =>
            {
                var body = Assert.IsType<LlsdXml.Map>(
                    LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                await posted.Writer.WriteAsync(body, ct);
                return GridFixture.Ok(string.Empty);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false,
                agentPreferencesStore: new MemoryAgentPreferencesStore());

            try
            {
                await grid.ConnectAsync(client, token);
                var first = await posted.Reader.ReadAsync(token);
                var second = await posted.Reader.ReadAsync(token);
                var perms = first.Entries.ContainsKey("default_object_perm_masks") ? first : second;
                var hover = ReferenceEquals(perms, first) ? second : first;
                Assert.Equal(0.0, Assert.IsType<LlsdXml.Scalar<double>>(hover.Entries["hover_height"]).Data);
                var masks = Assert.IsType<LlsdXml.Map>(perms.Entries["default_object_perm_masks"]);
                Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["Group"]).Data);
                Assert.Equal(0, Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["Everyone"]).Data);
                Assert.Equal((int)(ObjectPermissionBits.Move | ObjectPermissionBits.Transfer),
                    Assert.IsType<LlsdXml.Scalar<int>>(masks.Entries["NextOwner"]).Data);
                Assert.Equal(0f, client.Agent.HoverHeight);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private sealed class MemoryAgentPreferencesStore : IAgentPreferencesStore
        {
            public Dictionary<Guid, AgentPreferences> Values { get; } = [];
            public int Loads;
            public int Saves;

            public AgentPreferences? Load(Guid agentId)
            {
                Interlocked.Increment(ref Loads);
                return Values.GetValueOrDefault(agentId);
            }

            public void Save(Guid agentId, AgentPreferences preferences)
            {
                Interlocked.Increment(ref Saves);
                Values[agentId] = preferences;
            }
        }
    }
}

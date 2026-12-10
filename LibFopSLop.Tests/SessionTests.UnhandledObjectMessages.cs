using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task InboundObjectMaterialAndShapeMessagesAreCounted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var before = client.Objects.UnhandledMessages;

                grid.Simulator.Send(MessageId.ObjectMaterial, 120, SimMessages.ObjectMaterial(
                    GridFixture.Agent, GridFixture.Session, 43, 3));
                grid.Simulator.Send(MessageId.ObjectShape, 121, SimMessages.ObjectShape(
                    GridFixture.Agent, GridFixture.Session, 43, new SimPrimitiveShape()));

                while (true)
                {
                    var current = client.Objects.UnhandledMessages;
                    if (current.ObjectMaterial - before.ObjectMaterial >= 1
                        && current.ObjectShape - before.ObjectShape >= 1)
                    {
                        break;
                    }

                    await Task.Delay(10, token);
                }
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task InboundObjectExtraParamsUpdatesAndClearsTheObservedParameter()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ObjectChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            var position = new Vector3(120, 130, 25);
            var light = new SimLightParams(10, 20, 30, 255, 6f, 45f, 0.75f);
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 130, ObjectFull(
                    43, s_objectId, position, ObjectFlags.None));
                await ExpectEventAsync<ObjectChangedEvent>(reader, _ => true);
                Assert.Null(client.Objects.GetObserved().Single(item => item.Id == s_objectId).ExtraParams?.Light);

                grid.Simulator.Send(MessageId.ObjectExtraParams, 131, SimMessages.ObjectExtraParams(
                    GridFixture.Agent,
                    GridFixture.Session,
                    43,
                    SimExtraParamType.Light,
                    true,
                    SimMessages.EncodeLight(light)));
                var updated = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    item => item.Change == SceneChange.Updated && item.Object.Id == s_objectId);
                Assert.Equal(light, updated.Object.ExtraParams?.Light);

                grid.Simulator.Send(MessageId.ObjectExtraParams, 132, SimMessages.ObjectExtraParams(
                    GridFixture.Agent,
                    GridFixture.Session,
                    43,
                    SimExtraParamType.Light,
                    false,
                    SimMessages.EncodeLight(light)));
                var cleared = await ExpectEventAsync<ObjectChangedEvent>(reader,
                    item => item.Change == SceneChange.Updated && item.Object.Id == s_objectId);
                Assert.Null(cleared.Object.ExtraParams);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}

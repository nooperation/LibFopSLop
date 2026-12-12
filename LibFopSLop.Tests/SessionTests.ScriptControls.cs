using System.Buffers.Binary;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ScriptControlsPreserveRawDeltasAndReleaseRequiresPeerObservation()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ScriptControlsChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var body = new byte[13];
                body[0] = 2;
                body[1] = 1;
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), 0x80000001);
                body[6] = 1;
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 2);
                grid.Simulator.Send(MessageId.ScriptControlChange, 105, body);
                var taken = await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.Equal(105u, taken.PacketSequence);
                Assert.Equal(new[] { new ScriptControlChange(true, 0x80000001, true), new ScriptControlChange(false, 2, false) }, taken.Changes);
                Assert.True(client.Scripts.AnyControlGrabbed);
                Assert.False(client.Scripts.IsControlGrabbed(0));

                grid.Simulator.Send(MessageId.ScriptControlChange, 108, [1, 1, 4, 0, 0, 0, 0]);
                var held = await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.Equal(new ScriptControlChange(true, 4, false), Assert.Single(held.Changes));
                Assert.True(client.Scripts.IsControlGrabbed(2));
                await client.Scripts.RequestControlReleaseAsync(token);
                var request = await grid.Simulator.ExpectAsync(MessageId.ForceScriptControlRelease, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(32, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                grid.Simulator.Ack(106, request.Sequence);
                grid.Simulator.Send(MessageId.ScriptControlChange, 107, [1, 0, 1, 0, 0, 0, 0]);
                var released = await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.Equal(new ScriptControlChange(false, 1, false), Assert.Single(released.Changes));
                Assert.Equal(2, taken.Changes.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LeftButtonGrabbedFollowsTheCameraModeSpecificControl()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var changes = client.Subscribe<ScriptControlsChangedEvent>();
            await using var reader = changes.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);

                // A script takes CONTROL_ML_LBUTTON_DOWN (bit 30) without passing it to the agent.
                grid.Simulator.Send(MessageId.ScriptControlChange, 120, [1, 1, 0, 0, 0, 0x40, 0]);
                await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.True(client.Scripts.LeftButtonGrabbed(mouselook: true));
                Assert.False(client.Scripts.LeftButtonGrabbed(mouselook: false));

                // Passing the plain left button on to the agent still counts as grabbed
                // (LLAgent::leftButtonGrabbed includes mControlsTakenPassedOnCount, llagent.cpp:3493-3501).
                grid.Simulator.Send(MessageId.ScriptControlChange, 121, [1, 1, 0, 0, 0, 0x10, 1]);
                await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.True(client.Scripts.LeftButtonGrabbed(mouselook: false));

                // Releasing the mouselook control clears only that camera mode.
                grid.Simulator.Send(MessageId.ScriptControlChange, 122, [1, 0, 0, 0, 0, 0x40, 0]);
                await ExpectEventAsync<ScriptControlsChangedEvent>(reader, _ => true);
                Assert.False(client.Scripts.LeftButtonGrabbed(mouselook: true));
                Assert.True(client.Scripts.LeftButtonGrabbed(mouselook: false));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ScriptControlsRejectTruncatedOrTrailingRows()
        {
            Assert.False(SimMessages.TryReadScriptControlChanges([1, 1, 1, 0, 0, 0], out _));
            Assert.False(SimMessages.TryReadScriptControlChanges([0, 0], out _));
            Assert.True(SimMessages.TryReadScriptControlChanges([0], out var empty));
            Assert.Empty(empty);
        }
    }
}

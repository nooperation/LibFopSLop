using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Theory]
        [InlineData(false, "Choose")]
        [InlineData(true, "Text \u20ac +")]
        [InlineData(true, "")]
        public async Task ScriptDialogsReplyWithOriginalChannelIndexAndUtf8(bool textBox, string text)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = new Guid("00000000-0000-0000-0000-000000000005");
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(objectId, -1234, textBox));
                var request = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                Assert.Equal(objectId, request.ObjectId);
                Assert.Equal("Private fixture message", request.Message);
                Assert.Equal(GridFixture.Agent, Assert.Single(request.OwnerIds));
                Assert.Equal(textBox, request.IsTextBox);
                Assert.DoesNotContain("Private fixture message", request.ToString());
                if (textBox == false)
                {
                    Assert.Equal("ScriptDialogReplyKindMismatch", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.SubmitTextAsync(request.Id, text, token))).Code);
                    Assert.Equal("ScriptDialogButtonUnavailable", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(request.Id, 11, token))).Code);
                    await client.Scripts.ReplyDialogAsync(request.Id, 1, token);
                }
                else
                {
                    Assert.Equal("ScriptDialogReplyKindMismatch", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(request.Id, 0, token))).Code);
                    await client.Scripts.SubmitTextAsync(request.Id, text, token);
                }

                var answer = await grid.Simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.True((answer.Flags & PacketFlags.Reliable) != 0);
                Assert.True((answer.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(GridFixture.Agent, new Guid(answer.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(answer.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(objectId, new Guid(answer.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(-1234, BinaryPrimitives.ReadInt32LittleEndian(answer.Body.AsSpan(48)));
                Assert.Equal(textBox == true ? 0 : 1, BinaryPrimitives.ReadInt32LittleEndian(answer.Body.AsSpan(52)));
                Assert.Equal(Encoding.UTF8.GetByteCount(text) + 1, answer.Body[56]);
                Assert.Equal(text, Encoding.UTF8.GetString(answer.Body.AsSpan(57, answer.Body[56] - 1)));
                Assert.Equal(0, answer.Body[^1]);
                Assert.Empty(client.Scripts.PendingDialogs);
                Assert.Equal("ScriptDialogRequestUnavailable", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.DismissDialogAsync(request.Id, token))).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AnAnsweredScriptDialogCanBeOpenedAgainUnlessMuted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(objectId, -1234, false));
                var first = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                await client.Scripts.ReplyDialogAsync(first.Id, 1, token);
                await grid.Simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.Empty(client.Scripts.PendingDialogs);

                var again = await client.Scripts.ReopenDialogAsync(first, token);
                Assert.NotEqual(first.Id, again.Id);
                Assert.Equal(first.Buttons, again.Buttons);
                Assert.Equal(again.Id, Assert.Single(client.Scripts.PendingDialogs).Id);
                await client.Scripts.ReplyDialogAsync(again.Id, 0, token);
                var answer = await grid.Simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.Equal(objectId, new Guid(answer.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(-1234, BinaryPrimitives.ReadInt32LittleEndian(answer.Body.AsSpan(48)));
                Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(answer.Body.AsSpan(52)));

                client.Chat.Mute(objectId);
                Assert.Equal("ScriptDialogMuted", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReopenDialogAsync(first, token))).Code);
                Assert.Empty(client.Scripts.PendingDialogs);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptPromptsReplyToTheDeliveringNeighbourCircuit()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var dialogs = client.Subscribe<ScriptDialogRequestEvent>();
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            await using var dialogReader = dialogs.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var questionReader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var dialogObject = Guid.NewGuid();
            var questionObject = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.EnableSimulator, 105, EnableSimulatorBody(NeighborHandle, grid.NeighborEndPoint));
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);
                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Neighbor Isle", 0x1000));
                await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);

                // Neither object is known to the object tracker, so object-addressed routing would fall back to the
                // main circuit. The viewer replies to the host that delivered the prompt instead.
                grid.Neighbor.Send(MessageId.ScriptDialog, 102, ScriptDialogBody(dialogObject, -1234, false), PacketFlags.Reliable);
                var dialog = (await ExpectEventAsync<ScriptDialogRequestEvent>(dialogReader, item => item.Request.ObjectId == dialogObject)).Request;
                Assert.Equal(NeighborHandle, dialog.SenderRegionHandle);
                await client.Scripts.ReplyDialogAsync(dialog.Id, 1, token);
                var dialogReply = await grid.Neighbor.ExpectAsync(MessageId.ScriptDialogReply, token);
                Assert.Equal(dialogObject, new Guid(dialogReply.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ScriptDialogReply, TimeSpan.FromMilliseconds(300), token));

                grid.Neighbor.Send(MessageId.ScriptQuestion, 103, ScriptQuestionBody(questionObject, itemId, ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                var question = (await ExpectEventAsync<ScriptPermissionRequestEvent>(questionReader, item => item.Request.ObjectId == questionObject)).Request;
                Assert.Equal(NeighborHandle, question.SenderRegionHandle);
                await client.Scripts.AnswerPermissionsAsync(question.Id, ScriptPermissions.TriggerAnimation, token);
                var answer = await grid.Neighbor.ExpectAsync(MessageId.ScriptAnswerYes, token);
                Assert.Equal(questionObject, new Guid(answer.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(itemId, new Guid(answer.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal((uint)ScriptPermissions.TriggerAnimation, BinaryPrimitives.ReadUInt32LittleEndian(answer.Body.AsSpan(64)));
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ScriptAnswerYes, TimeSpan.FromMilliseconds(300), token));
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptDialogsRespectOwnerMutesAndReplacementAndDismissLocally()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>(capacity: 1);
            using var closed = client.Subscribe<ScriptDialogRequestClosedEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                client.Chat.Mute(GridFixture.Agent);
                for (var sequence = 105u; sequence < 205u; sequence++)
                {
                    grid.Simulator.Send(MessageId.ScriptDialog, sequence, ScriptDialogBody(Guid.NewGuid(), -1234, false));
                }
                grid.Simulator.Send(MessageId.ScriptDialog, 205, ScriptDialogBody(objectId, -1234, false, ownerId: GridFixture.Session));
                var first = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                Assert.Single(client.Scripts.PendingDialogs);
                grid.Simulator.Send(MessageId.ScriptDialog, 207, ScriptDialogBody(objectId, -1234, true, ownerId: GridFixture.Session));
                var second = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                // Both dialogs from the same object and channel stay pending, as separate viewer notifications.
                Assert.Equal(2, client.Scripts.PendingDialogs.Count);
                // A stale retransmission (lower sequence) is still ignored.
                grid.Simulator.Send(MessageId.ScriptDialog, 206, ScriptDialogBody(objectId, -1234, false, ownerId: GridFixture.Session));
                grid.Simulator.Send(MessageId.StartPingCheck, 208, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Equal(2, client.Scripts.PendingDialogs.Count);

                // Replying to the older dialog is still possible and closes only that prompt.
                var replying = client.Scripts.ReplyDialogAsync(first.Id, 1, token);
                await grid.Simulator.ExpectAsync(MessageId.ScriptDialogReply, token);
                await replying;
                Assert.Equal(second.Id, Assert.Single(client.Scripts.PendingDialogs).Id);
                await client.Scripts.DismissDialogAsync(second.Id, token);
                await ExpectEventAsync<ScriptDialogRequestClosedEvent>(closedReader, value => value.RequestId == second.Id && value.Code == "Dismissed");
                Assert.Empty(client.Scripts.PendingDialogs);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptDialogMuteAddsAnObjectMuteAndSendsNoReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(objectId, -1234, false, ownerId: GridFixture.Session));
                var request = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;

                await client.Scripts.MuteDialogAsync(request.Id, token);
                var mute = await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                Assert.Equal(objectId, new Guid(mute.Body.AsSpan(32, 16), bigEndian: true));
                var nameLength = mute.Body[48];
                var typeOffset = 49 + nameLength;
                Assert.Equal((int)ObjectMuteType.Object, BinaryPrimitives.ReadInt32LittleEndian(mute.Body.AsSpan(typeOffset)));
                Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(mute.Body.AsSpan(typeOffset + 4)));
                Assert.Contains(client.Chat.AppliedServerMutes, entry => entry.Id == objectId && entry.Type == ObjectMuteType.Object);

                // Muting sends no ScriptDialogReply; answering afterwards is refused as muted.
                Assert.Equal("ScriptDialogMuted", (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(request.Id, 0, token))).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ADialogOfAWornObjectIsMutedForTheNextSignInToo()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            var worn = Guid.NewGuid();
            var wornAgain = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(60, Guid.NewGuid(), new Vector3(120, 130, 25), ObjectFlags.None, pcode: 47));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(61, worn, Vector3.Zero, ObjectFlags.None, parentLocalId: 60, state: 0x20));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, value => value.Object.Id == worn);
                grid.Simulator.Send(MessageId.ScriptDialog, 107, ScriptDialogBody(worn, -1234, false));
                var request = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;

                await client.Scripts.MuteDialogAsync(request.Id, token);
                Assert.Contains(client.Chat.AppliedServerMutes, entry => entry.Id == worn && entry.Type == ObjectMuteType.Object);
                Assert.Contains(client.Chat.AppliedServerMutes, entry => entry.Type == ObjectMuteType.ByName && entry.Name == request.ObjectName);
                Assert.True(client.Chat.IsMuted(worn));

                // The same thing with the id it gets when it is worn again
                grid.Simulator.Send(MessageId.ScriptDialog, 108, ScriptDialogBody(wornAgain, -1234, false));
                grid.Simulator.Send(MessageId.ScriptDialog, 109, ScriptDialogBody(wornAgain, -1234, true));
                await Task.Delay(300, token);
                Assert.DoesNotContain(client.Scripts.PendingDialogs, pending => pending.ObjectId == wornAgain);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task WhatAScriptAsksRightAfterSignInWaitsForTheListOfWhatIsBlocked()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var directory = Path.Combine(Path.GetTempPath(), "libfopslop-mute-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var blocked = Guid.NewGuid();
                var other = Guid.NewGuid();
                await File.WriteAllTextAsync(Path.Combine(directory, GridFixture.Agent.ToString("D") + ".cached_mute"), $"2 {blocked:D} Blocked thing|0\n", token);
                using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { MuteCacheDirectory = directory, HoldQuestionsUntilMutesAreKnown = true };
                await using var client = grid.CreateClient(enableDisplayNames: false);
                using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
                await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
                try
                {
                    await grid.ConnectAsync(client, token);
                    await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                    // What is worn asks at once, before the simulator has answered
                    grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(blocked, -1234, false));
                    grid.Simulator.Send(MessageId.ScriptQuestion, 106, ScriptQuestionBody(blocked, Guid.NewGuid(), ScriptPermissions.TriggerAnimation));
                    grid.Simulator.Send(MessageId.ScriptDialog, 107, ScriptDialogBody(other, -1234, false));
                    await Task.Delay(300, token);
                    Assert.Empty(client.Scripts.PendingDialogs);
                    Assert.Empty(client.Scripts.PendingPermissions);

                    grid.Simulator.Send(MessageId.UseCachedMuteList, 108, GridFixture.Agent.ToByteArray(bigEndian: true), PacketFlags.Reliable);
                    var shown = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                    Assert.Equal(other, shown.ObjectId);
                    Assert.Equal(other, Assert.Single(client.Scripts.PendingDialogs).ObjectId);
                    Assert.Empty(client.Scripts.PendingPermissions);

                    // Later ones do not wait
                    grid.Simulator.Send(MessageId.ScriptDialog, 109, ScriptDialogBody(Guid.NewGuid(), -5, false));
                    await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true);
                }
                finally
                {
                    grid.Simulator.ClosePeer();
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public async Task WhatAScriptAsksDoesNotWaitLongForAListThatDoesNotCome()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { HoldQuestionsUntilMutesAreKnown = true };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var asking = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(asking, -1234, false));
                await Task.Delay(300, token);
                Assert.Empty(client.Scripts.PendingDialogs);

                grid.Clock.Advance(TimeSpan.FromSeconds(11));
                Assert.Equal(asking, (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task WhenTooManyQuestionsWaitTheEarlierOnesComeFirst()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { HoldQuestionsUntilMutesAreKnown = true };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var asking = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                // One more than are held, the first and the last of the same script
                for (var index = 0; index <= 32; index++)
                {
                    grid.Simulator.Send(MessageId.ScriptDialog, 105 + (uint)index, ScriptDialogBody(index is 0 or 32 ? asking : Guid.NewGuid(), -1234, index == 32));
                }

                var first = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, item => item.Request.ObjectId == asking)).Request;
                var last = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, item => item.Request.ObjectId == asking)).Request;
                Assert.False(first.IsTextBox);
                Assert.True(last.IsTextBox);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task WhatWaitedForTheListComesBeforeALaterQuestionOfTheSameScript()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot") { HoldQuestionsUntilMutesAreKnown = true };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var prompts = client.Subscribe<ScriptDialogRequestEvent>();
            await using var reader = prompts.ReadAllAsync(token).GetAsyncEnumerator(token);
            var asking = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.ExpectAsync(MessageId.MuteListRequest, token);
                grid.Simulator.Send(MessageId.ScriptDialog, 105, ScriptDialogBody(asking, -1234, false));
                await Task.Delay(300, token);
                Assert.Empty(client.Scripts.PendingDialogs);

                // The list and the next question in one go: the session may read the question before it lets the first one
                // go, and by its sequence the first one would then be an old repeat
                grid.Simulator.Send(MessageId.UseCachedMuteList, 106, GridFixture.Agent.ToByteArray(bigEndian: true), PacketFlags.Reliable);
                grid.Simulator.Send(MessageId.ScriptDialog, 107, ScriptDialogBody(asking, -1234, true));
                var first = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                var second = (await ExpectEventAsync<ScriptDialogRequestEvent>(reader, _ => true)).Request;
                Assert.False(first.IsTextBox);
                Assert.True(second.IsTextBox);
                Assert.Equal(2, client.Scripts.PendingDialogs.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptTextRejectsOversizedInvalidUnicodeAndNullCharactersBeforeConnecting()
        {
            await using var client = new SecondLifeClient();
            foreach (var text in new[] { new string('x', 251), new string('\u20ac', 84), new string((char)0xd800, 1), "text\0suffix" })
            {
                await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Scripts.SubmitTextAsync(Guid.NewGuid(), text, TestContext.Current.CancellationToken));
            }
        }

        [Fact]
        public void ScriptDialogParserAcceptsLegacyOwnersButRejectsTruncatedOwnerData()
        {
            var body = ScriptDialogBody(Guid.NewGuid(), -1234, true);
            Assert.True(SimMessages.TryReadScriptDialog(body, out _));
            Assert.True(SimMessages.TryReadScriptDialog(body.AsSpan(0, body.Length - 17), out var legacy));
            Assert.Empty(legacy.OwnerIds);
            Assert.False(SimMessages.TryReadScriptDialog(body.AsSpan(0, body.Length - 1), out _));
            Assert.False(SimMessages.TryReadScriptDialog(body.Concat(new byte[] { 0 }).ToArray(), out _));
        }

        private static byte[] ScriptDialogBody(Guid objectId, int channel, bool textBox, Guid? ownerId = null)
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            foreach (var text in new[] { "Fixture", "Resident", "Fixture object" })
            {
                WriteDialogString(writer, text, wide: false);
            }
            WriteDialogString(writer, "Private fixture message", wide: true);
            writer.Write(channel);
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            var buttons = textBox == true ? new[] { SimMessages.ScriptTextBoxMarker } : new[] { "Skip", "Choose" };
            writer.Write((byte)buttons.Length);
            foreach (var label in buttons)
            {
                WriteDialogString(writer, label, wide: false);
            }
            writer.Write((byte)1);
            writer.Write((ownerId ?? GridFixture.Agent).ToByteArray(bigEndian: true));
            return body.ToArray();
        }

        private static void WriteDialogString(BinaryWriter writer, string text, bool wide)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            if (wide == true)
            {
                writer.Write((ushort)(bytes.Length + 1));
            }
            else
            {
                writer.Write((byte)(bytes.Length + 1));
            }
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}

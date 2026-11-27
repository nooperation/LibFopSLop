using System.Buffers.Binary;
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
                    Assert.Equal("ScriptDialogReplyKindMismatch",
                        (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.SubmitTextAsync(request.Id, text, token))).Code);
                    Assert.Equal("ScriptDialogButtonUnavailable",
                        (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(request.Id, 11, token))).Code);
                    await client.Scripts.ReplyDialogAsync(request.Id, 1, token);
                }
                else
                {
                    Assert.Equal("ScriptDialogReplyKindMismatch",
                        (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(request.Id, 0, token))).Code);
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
                Assert.Equal("ScriptDialogRequestUnavailable",
                    (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.DismissDialogAsync(request.Id, token))).Code);
            }
            finally
            {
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
                grid.Simulator.Send(MessageId.ScriptDialog, 206, ScriptDialogBody(objectId, -1234, false, ownerId: GridFixture.Session));
                Assert.Equal("ScriptDialogRequestUnavailable",
                    (await Assert.ThrowsAsync<ScriptDialogException>(() => client.Scripts.ReplyDialogAsync(first.Id, 1, token))).Code);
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

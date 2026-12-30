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
        [InlineData(false)]
        [InlineData(true)]
        public async Task ScriptPermissionsRequireExplicitAnswerAndExactIdentity(bool deny)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                const ScriptPermissions Offered = ScriptPermissions.TriggerAnimation | ScriptPermissions.DebitMoney;
                grid.Simulator.Send(MessageId.ScriptQuestion, 105, ScriptQuestionBody(objectId, itemId, Offered));
                var prompt = await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true);
                var request = prompt.Request;
                Assert.Equal(objectId, request.ObjectId);
                Assert.Equal(itemId, request.ItemId);
                Assert.Equal(Offered, request.Requested);
                Assert.Single(client.Scripts.PendingPermissions);
                Assert.DoesNotContain("Untrusted owner label", request.ToString());
                var rejected = await Assert.ThrowsAsync<ScriptPermissionException>(() => client.Scripts.AnswerPermissionsAsync(request.Id, ScriptPermissions.TakeControls, token));
                Assert.Equal("ScriptPermissionNotRequested", rejected.Code);
                Assert.Single(client.Scripts.PendingPermissions);
                using var canceled = new CancellationTokenSource();
                await canceled.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Scripts.AnswerPermissionsAsync(request.Id, ScriptPermissions.TriggerAnimation, canceled.Token));
                Assert.Single(client.Scripts.PendingPermissions);

                var granted = deny == true ? ScriptPermissions.None : ScriptPermissions.TriggerAnimation;
                await client.Scripts.AnswerPermissionsAsync(request.Id, granted, token);
                var answer = await grid.Simulator.ExpectAsync(MessageId.ScriptAnswerYes, token);
                Assert.True((answer.Flags & PacketFlags.Reliable) != 0);
                Assert.False((answer.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(68, answer.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(answer.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(answer.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(objectId, new Guid(answer.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(itemId, new Guid(answer.Body.AsSpan(48, 16), bigEndian: true));
                Assert.Equal((uint)granted, BinaryPrimitives.ReadUInt32LittleEndian(answer.Body.AsSpan(64)));
                Assert.Empty(client.Scripts.PendingPermissions);
                Assert.Equal("ScriptPermissionRequestUnavailable", (await Assert.ThrowsAsync<ScriptPermissionException>(() => client.Scripts.AnswerPermissionsAsync(request.Id, granted, token))).Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MutingAScriptQuestionMutesTheTaskAndDropsPendingQuestions()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            using var closed = client.Subscribe<ScriptPermissionRequestClosedEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptQuestion, 105, ScriptQuestionBody(objectId, Guid.NewGuid(), ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                var first = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                // A second question from the same task is also pending and must be purged.
                grid.Simulator.Send(MessageId.ScriptQuestion, 106, ScriptQuestionBody(objectId, Guid.NewGuid(), ScriptPermissions.TakeControls), PacketFlags.Reliable);
                var second = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                Assert.Equal(2, client.Scripts.PendingPermissions.Count);

                await client.Scripts.MuteRequestAsync(first.Id, token);
                var mute = await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                Assert.Equal(objectId, new Guid(mute.Body.AsSpan(32, 16), bigEndian: true));
                var closedCodes = new Dictionary<Guid, string>();
                while (closedCodes.Count < 2)
                {
                    Assert.True(await closedReader.MoveNextAsync());
                    closedCodes[closedReader.Current.RequestId] = closedReader.Current.Code;
                }

                Assert.Equal("Muted", closedCodes[first.Id]);
                Assert.Equal("Muted", closedCodes[second.Id]);
                Assert.Empty(client.Scripts.PendingPermissions);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task AQuestionOfAWornObjectIsMutedForTheNextSignInToo()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            using var objects = client.Subscribe<ObjectChangedEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var objectReader = objects.ReadAllAsync(token).GetAsyncEnumerator(token);
            var worn = Guid.NewGuid();
            var wornAgain = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ObjectUpdate, 105, ObjectFull(60, Guid.NewGuid(), new Vector3(120, 130, 25), ObjectFlags.None, pcode: 47));
                grid.Simulator.Send(MessageId.ObjectUpdate, 106, ObjectFull(61, worn, Vector3.Zero, ObjectFlags.None, parentLocalId: 60, state: 0x20));
                await ExpectEventAsync<ObjectChangedEvent>(objectReader, value => value.Object.Id == worn);
                grid.Simulator.Send(MessageId.ScriptQuestion, 107, ScriptQuestionBody(worn, Guid.NewGuid(), ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                var request = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;

                await client.Scripts.MuteRequestAsync(request.Id, token);
                Assert.Contains(client.Chat.AppliedServerMutes, entry => entry.Id == worn && entry.Type == ObjectMuteType.Object);
                Assert.Contains(client.Chat.AppliedServerMutes, entry => entry.Type == ObjectMuteType.ByName && entry.Name == request.ObjectName);

                // The same thing with the id it gets when it is worn again
                grid.Simulator.Send(MessageId.ScriptQuestion, 108, ScriptQuestionBody(wornAgain, Guid.NewGuid(), ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                await Task.Delay(300, token);
                Assert.Empty(client.Scripts.PendingPermissions);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task BlockingAResidentEndsTheQuestionsOfTheirObjects()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            using var closed = client.Subscribe<ScriptPermissionRequestClosedEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            void Ask(uint sequence, string owner) => grid.Simulator.Send(MessageId.ScriptQuestion, sequence,
                ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), ScriptPermissions.TriggerAnimation, ownerName: owner), PacketFlags.Reliable);
            try
            {
                await grid.ConnectAsync(client, token);
                Ask(105, "Noisy Resident");
                var noisy = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                Ask(106, "Quiet Resident");
                var quiet = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;

                // Only their voice: the objects may still ask
                var resident = Guid.NewGuid();
                await client.Chat.AddServerMuteAsync(resident, "Noisy Resident", ObjectMuteType.Agent, ObjectMuteFlags.DontMuteVoiceChat, token);
                Assert.Equal(2, client.Scripts.PendingPermissions.Count);

                await client.Chat.AddServerMuteAsync(resident, "Noisy Resident", ObjectMuteType.Agent, 0, token);
                Assert.True(await closedReader.MoveNextAsync());
                Assert.Equal((noisy.Id, "Muted"), (closedReader.Current.RequestId, closedReader.Current.Code));
                Assert.Equal(quiet.Id, Assert.Single(client.Scripts.PendingPermissions).Id);

                // Another object of theirs says nothing any more, and the next one of somebody else does
                Ask(107, "Noisy Resident");
                Ask(108, "Third Resident");
                Assert.Equal("Third Resident", (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request.OwnerName);
                Assert.Equal(2, client.Scripts.PendingPermissions.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptAnswerOptionsMuteTheObjectAfterTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptQuestion, 105, ScriptQuestionBody(objectId, Guid.NewGuid(), ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                var request = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                await client.Scripts.AnswerPermissionsAsync(request.Id, ScriptPermissions.TriggerAnimation, new ScriptPermissionAnswerOptions(MuteObject: true), token);
                var answer = await grid.Simulator.ExpectAsync(MessageId.ScriptAnswerYes, token);
                Assert.Equal(objectId, new Guid(answer.Body.AsSpan(32, 16), bigEndian: true));
                var mute = await grid.Simulator.ExpectAsync(MessageId.UpdateMuteListEntry, token);
                Assert.Equal(objectId, new Guid(mute.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(mute.Body.AsSpan(32 + 16 + 1 + "Fixture script object".Length + 1)));
                var entry = Assert.Single(client.Chat.AppliedServerMutes);
                Assert.Equal(objectId, entry.Id);
                Assert.Equal(ObjectMuteType.Object, entry.Type);
                Assert.Equal("Fixture script object", entry.Name);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptPermissionReplacementRejectsStalePromptsAndAllowsExperienceGrants()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                grid.Simulator.Send(MessageId.ScriptQuestion, 105, ScriptQuestionBody(objectId, itemId, ScriptPermissions.DebitMoney));
                var first = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                grid.Simulator.Send(MessageId.ScriptQuestion, 107, ScriptQuestionBody(objectId, itemId, ScriptPermissions.TriggerAnimation, GridFixture.Session));
                var second = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                grid.Simulator.Send(MessageId.ScriptQuestion, 106, ScriptQuestionBody(objectId, itemId, ScriptPermissions.DebitMoney));
                Assert.Equal("ScriptPermissionRequestUnavailable",
                    (await Assert.ThrowsAsync<ScriptPermissionException>(() => client.Scripts.AnswerPermissionsAsync(first.Id, ScriptPermissions.DebitMoney, token))).Code);
                Assert.Equal(second.Id, Assert.Single(client.Scripts.PendingPermissions).Id);
                await client.Scripts.AnswerPermissionsAsync(second.Id, ScriptPermissions.TriggerAnimation, token);
                var answer = await grid.Simulator.ExpectAsync(MessageId.ScriptAnswerYes, token);
                Assert.Equal((uint)ScriptPermissions.TriggerAnimation, BinaryPrimitives.ReadUInt32LittleEndian(answer.Body.AsSpan(64)));
                Assert.Empty(client.Scripts.PendingPermissions);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptPermissionPendingStateIsBoundedAndExpiresWithoutGranting()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            using var diagnostics = client.Subscribe<ScriptPermissionDiagnosticEvent>();
            using var closed = client.Subscribe<ScriptPermissionRequestClosedEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var diagnosticReader = diagnostics.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var closedReader = closed.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                for (var index = 0; index < 64; index++)
                {
                    // A distinct owner per request avoids the viewer's per-owner 5-per-10-second throttle.
                    grid.Simulator.Send(MessageId.ScriptQuestion, (uint)(105 + index),
                        ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), ScriptPermissions.TriggerAnimation, ownerName: $"Owner {index}"));
                    await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true);
                }
                grid.Simulator.Send(MessageId.ScriptQuestion, 169, ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), ScriptPermissions.TriggerAnimation));
                await ExpectEventAsync<ScriptPermissionDiagnosticEvent>(diagnosticReader, value => value.Code == "ScriptPermissionPendingLimit");
                Assert.Equal(64, client.Scripts.PendingPermissions.Count);
                var expiredId = client.Scripts.PendingPermissions[0].Id;
                var keepAlive = client.Scripts.PendingPermissions.First(request => request.Id != expiredId);
                // 43 steps stay under the half hour, one more passes it
                for (var index = 0; index < 43; index++)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(41));
                    var ping = await grid.Simulator.ExpectAsync(MessageId.StartPingCheck, token);
                    grid.Simulator.Send(MessageId.CompletePingCheck, (uint)(170 + 2 * index), [ping.Body[0]], PacketFlags.None);
                    grid.Simulator.Send(MessageId.ScriptQuestion, (uint)(171 + 2 * index), ScriptQuestionBody(keepAlive.ObjectId, keepAlive.ItemId, ScriptPermissions.TriggerAnimation));
                    await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true);
                }
                grid.Clock.Advance(TimeSpan.FromSeconds(41));
                await ExpectEventAsync<ScriptPermissionRequestClosedEvent>(closedReader, value => value.RequestId == expiredId && value.Code == "Expired");
                Assert.Equal("ScriptPermissionRequestUnavailable",
                    (await Assert.ThrowsAsync<ScriptPermissionException>(() => client.Scripts.AnswerPermissionsAsync(expiredId, ScriptPermissions.TriggerAnimation, token))).Code);
                Assert.Single(client.Scripts.PendingPermissions);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptQuestionsFromMutedObjectsAreDropped()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var objectId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                client.Chat.Mute(objectId);
                grid.Simulator.Send(MessageId.ScriptQuestion, 105, ScriptQuestionBody(objectId, itemId, ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);

                grid.Simulator.Send(MessageId.StartPingCheck, 106, [1, 0, 0, 0, 0], PacketFlags.None);
                await grid.Simulator.ExpectAsync(MessageId.CompletePingCheck, token);
                Assert.Empty(client.Scripts.PendingPermissions);

                client.Chat.Unmute(objectId);
                grid.Simulator.Send(MessageId.ScriptQuestion, 107, ScriptQuestionBody(objectId, itemId, ScriptPermissions.TriggerAnimation), PacketFlags.Reliable);
                var request = (await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true)).Request;
                Assert.Equal(objectId, request.ObjectId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ScriptQuestionsAreThrottledPerOwner()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var questions = client.Subscribe<ScriptPermissionRequestEvent>();
            using var diagnostics = client.Subscribe<ScriptPermissionDiagnosticEvent>();
            await using var reader = questions.ReadAllAsync(token).GetAsyncEnumerator(token);
            await using var diagnosticReader = diagnostics.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                for (var index = 0; index < 5; index++)
                {
                    grid.Simulator.Send(
                        MessageId.ScriptQuestion,
                        (uint)(105 + index),
                        ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), ScriptPermissions.TriggerAnimation, ownerName: "Throttled Owner"));
                    await ExpectEventAsync<ScriptPermissionRequestEvent>(reader, _ => true);
                }

                Assert.Equal(5, client.Scripts.PendingPermissions.Count);
                grid.Simulator.Send(MessageId.ScriptQuestion, 110, ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), ScriptPermissions.TriggerAnimation, ownerName: "Throttled Owner"));
                var diagnostic = await ExpectEventAsync<ScriptPermissionDiagnosticEvent>(diagnosticReader, item => item.Code == "ScriptPermissionThrottled");
                Assert.Equal("ScriptPermissionThrottled", diagnostic.Code);
                Assert.Equal(5, client.Scripts.PendingPermissions.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void ScriptQuestionParserPreservesUnknownBitsAndOptionalExperience()
        {
            var body = ScriptQuestionBody(Guid.NewGuid(), Guid.NewGuid(), (ScriptPermissions)0x80000010u, GridFixture.Session);
            Assert.True(SimMessages.TryReadScriptQuestion(body, out var question));
            Assert.Equal(0x80000010u, question.Questions);
            Assert.Equal(GridFixture.Session, question.ExperienceId);
            Assert.True(SimMessages.TryReadScriptQuestion(body.AsSpan(0, body.Length - 16), out var legacy));
            Assert.Equal(Guid.Empty, legacy.ExperienceId);
            Assert.False(SimMessages.TryReadScriptQuestion(body.AsSpan(0, body.Length - 1), out _));
            Assert.False(SimMessages.TryReadScriptQuestion(body.Concat(new byte[] { 0 }).ToArray(), out _));
        }

        [Fact]
        public async Task ScriptPermissionsRejectUnsupportedGrantsBeforeConnecting()
        {
            await using var client = new SecondLifeClient();
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Scripts.AnswerPermissionsAsync(Guid.Empty, ScriptPermissions.None, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Scripts.AnswerPermissionsAsync(Guid.NewGuid(), (ScriptPermissions)(1 << 14), TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task ScriptRevocationQueuesOnlyPersonalSupportedMaskWithUnencodedFraming()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var objectId = Guid.NewGuid();
            try
            {
                await grid.ConnectAsync(client, token);
                await client.Scripts.RequestPermissionRevocationAsync(objectId, cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.RevokePermissions, token);
                Assert.True((request.Flags & PacketFlags.Reliable) != 0);
                Assert.False((request.Flags & PacketFlags.ZeroCoded) != 0);
                Assert.Equal(52, request.Body.Length);
                Assert.Equal(GridFixture.Agent, new Guid(request.Body.AsSpan(0, 16), bigEndian: true));
                Assert.Equal(GridFixture.Session, new Guid(request.Body.AsSpan(16, 16), bigEndian: true));
                Assert.Equal(objectId, new Guid(request.Body.AsSpan(32, 16), bigEndian: true));
                Assert.Equal(0x8010u, BinaryPrimitives.ReadUInt32LittleEndian(request.Body.AsSpan(48)));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(ScriptPermissions.None)]
        [InlineData(ScriptPermissions.DebitMoney)]
        [InlineData(ScriptPermissions.TriggerAnimation | ScriptPermissions.TakeControls)]
        public async Task ScriptRevocationRejectsMasksTheServerWouldSilentlyDrop(ScriptPermissions permissions)
        {
            await using var client = new SecondLifeClient();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Scripts.RequestPermissionRevocationAsync(Guid.NewGuid(), permissions, TestContext.Current.CancellationToken));
        }

        private static byte[] ScriptQuestionBody(Guid objectId, Guid itemId, ScriptPermissions permissions, Guid experienceId = default, string ownerName = "Untrusted owner label")
        {
            using var body = new MemoryStream();
            using var writer = new BinaryWriter(body);
            writer.Write(objectId.ToByteArray(bigEndian: true));
            writer.Write(itemId.ToByteArray(bigEndian: true));
            foreach (var text in new[] { "Fixture script object", ownerName })
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                writer.Write((byte)(bytes.Length + 1));
                writer.Write(bytes);
                writer.Write((byte)0);
            }
            writer.Write((uint)permissions);
            writer.Write(experienceId.ToByteArray(bigEndian: true));
            return body.ToArray();
        }
    }
}

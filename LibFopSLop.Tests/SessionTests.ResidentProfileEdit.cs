using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ProfileNotesClearAcceptsViewerSparseEmptyReadback()
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var wrote = false;
            grid.ResidentProfileHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Put)
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    var field = Assert.Single(body.Entries);
                    Assert.Equal("notes", field.Key);
                    Assert.Equal(string.Empty, Assert.IsType<LlsdXml.Scalar<string>>(field.Value).Data);
                    wrote = true;
                    return GridFixture.Ok("");
                }

                var notes = wrote == true ? "" : "<key>notes</key><string>Original</string>";
                return GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid>{notes}</map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                var profile = await client.Avatar.SetNotesAsync(GridFixture.Agent, string.Empty, deadline.Token);
                Assert.True(wrote);
                Assert.Equal(string.Empty, profile.Notes);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("sl_about_text")]
        [InlineData("fl_about_text")]
        [InlineData("notes")]
        public async Task ProfileTextEditWritesOnlyRequestedFieldAndRequiresReadbackNotHttpAcceptance(string fieldName)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var reads = 0;
            var writes = 0;
            var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readbackRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readback = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            const string Description = "Hello & goodbye\nSecond line";
            var agentId = fieldName == "notes" ? Guid.Parse("00000000-0000-0000-0000-000000000002") : GridFixture.Agent;
            var otherFieldName = fieldName == "sl_about_text" ? "fl_about_text" : "sl_about_text";
            grid.ResidentProfileHandler = async (request, ct) =>
            {
                Assert.Equal($"/profile/{agentId:D}", request.RequestUri!.AbsolutePath);
                if (request.Method == HttpMethod.Put)
                {
                    writes++;
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    var field = Assert.Single(body.Entries);
                    Assert.Equal(fieldName, field.Key);
                    Assert.Equal(Description, Assert.IsType<LlsdXml.Scalar<string>>(field.Value).Data);
                    accepted.SetResult();
                    return GridFixture.Ok("");
                }

                reads++;
                if (reads == 1)
                {
                    return GridFixture.Ok($"<llsd><map><key>id</key><uuid>{agentId:D}</uuid><key>{fieldName}</key><string>Original</string></map></llsd>");
                }

                readbackRequested.SetResult();
                return await readback.Task.WaitAsync(ct);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var updating = fieldName switch
                {
                    "sl_about_text" => client.Avatar.SetAboutAsync(Description, token),
                    "fl_about_text" => client.Avatar.SetFirstLifeAboutAsync(Description, token),
                    _ => client.Avatar.SetNotesAsync(agentId, Description, token),
                };
                await accepted.Task.WaitAsync(token);
                await readbackRequested.Task.WaitAsync(token);
                Assert.False(updating.IsCompleted);
                readback.SetResult(GridFixture.Ok(
                    $"<llsd><map><key>id</key><uuid>{agentId:D}</uuid><key>{fieldName}</key><string>Hello &amp; goodbye\nSecond line</string>"
                    + $"<key>{otherFieldName}</key><string>Unchanged</string></map></llsd>"));
                var result = await updating;
                var actual = fieldName switch
                {
                    "sl_about_text" => result.About,
                    "fl_about_text" => result.FirstLifeAbout,
                    _ => result.Notes,
                };
                Assert.Equal(Description, actual);
                Assert.Equal("Unchanged", fieldName == "sl_about_text" ? result.FirstLifeAbout : result.About);
                Assert.Equal(1, writes);
                Assert.Equal(2, reads);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("hide_age", true)]
        [InlineData("hide_age", false)]
        [InlineData("allow_publish", true)]
        [InlineData("allow_publish", false)]
        public async Task ProfileSettingWritesOneOwnBooleanFieldAndConfirmsReadback(string fieldName, bool value)
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var wrote = false;
            grid.ResidentProfileHandler = async (request, ct) =>
            {
                Assert.Equal($"/profile/{GridFixture.Agent:D}", request.RequestUri!.AbsolutePath);
                if (request.Method == HttpMethod.Put)
                {
                    var body = Assert.IsType<LlsdXml.Map>(LlsdXml.Read(XDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
                    var field = Assert.Single(body.Entries);
                    Assert.Equal(fieldName, field.Key);
                    Assert.Equal(value, Assert.IsType<LlsdXml.Scalar<bool>>(field.Value).Data);
                    wrote = true;
                    return GridFixture.Ok("");
                }

                var actual = wrote == true ? value : value == false;
                var boolean = actual == true ? "true" : "false";
                return GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid><key>{fieldName}</key><boolean>{boolean}</boolean></map></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                var profile = fieldName == "hide_age"
                    ? await client.Avatar.SetHideAgeAsync(value, deadline.Token)
                    : await client.Avatar.SetAllowPublishAsync(value, deadline.Token);
                Assert.True(wrote);
                Assert.Equal(value, fieldName == "hide_age" ? profile.HideAge : profile.AllowPublish);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ProfileSettingWithUnknownSupportDoesNotSendMutation(bool hideAge)
        {
            using var deadline = Watchdog();
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ResidentProfileHandler = (request, ct) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"<llsd><map><key>id</key><uuid>{GridFixture.Agent:D}</uuid></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, deadline.Token);
                var error = await Assert.ThrowsAsync<ResidentProfileException>(() => hideAge == true
                    ? client.Avatar.SetHideAgeAsync(true, deadline.Token)
                    : client.Avatar.SetAllowPublishAsync(true, deadline.Token));
                Assert.Equal("ResidentProfileSettingUnavailable", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("control")]
        [InlineData("unicode")]
        [InlineData("xml")]
        [InlineData("oversized")]
        public async Task ProfileDescriptionRejectsInvalidTextBeforeConnection(string invalid)
        {
            var text = invalid switch
            {
                "control" => "bad\0text",
                "unicode" => new string('\ud800', 1),
                "xml" => "\uffff",
                _ => new string('x', AvatarClient.MaximumProfileDescriptionBytes + 1),
            };
            await using var client = new SecondLifeClient();
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Avatar.SetAboutAsync(text, TestContext.Current.CancellationToken));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Avatar.SetFirstLifeAboutAsync(text, TestContext.Current.CancellationToken));
            var notes = invalid == "oversized" ? new string('x', AvatarClient.MaximumResidentNotesBytes + 1) : text;
            await Assert.ThrowsAnyAsync<ArgumentException>(() => client.Avatar.SetNotesAsync(GridFixture.Agent, notes, TestContext.Current.CancellationToken));
        }
    }
}

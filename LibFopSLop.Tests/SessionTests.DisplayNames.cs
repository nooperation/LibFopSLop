using System.Net;
using System.Threading.Channels;
using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task CapabilitiesWorkWithoutDisplayNamesAndRouteOtherEventsInOrder()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false, receiveSimulatorEvents: true);
            await using var events = client.ReadEventsAsync(token).GetAsyncEnumerator();
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Contains("FutureCapability", client.Capabilities.GetGranted());
                Assert.DoesNotContain("InsecureCapability", client.Capabilities.GetGranted());
                var response = await client.Capabilities.SendAsync("FutureCapability", HttpMethod.Put, token,
                    "fixture payload"u8.ToArray(), "application/octet-stream", "child?mode=test");
                Assert.Equal(200, response.Status);
                Assert.Equal("ok"u8.ToArray(), response.Body.ToArray());
                await Assert.ThrowsAsync<ArgumentException>(() => client.Capabilities.SendAsync("FutureCapability", HttpMethod.Get, token, resource: "../outside"));
                var missing = await Assert.ThrowsAsync<GridException>(() => client.Capabilities.SendAsync("Missing", HttpMethod.Get, token));
                Assert.Equal(GridErrorCode.CapabilityNotGranted, missing.Code);
                await Assert.ThrowsAsync<ArgumentException>(() => client.Capabilities.SendAsync("EventQueueGet", HttpMethod.Post, token));

                var first = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("undef", first.Ack.Name.LocalName);
                first.Batch.SetResult("""
                    <llsd><map><key>id</key><string>cursor</string><key>events</key><array>
                    <map><key>message</key><string>FutureEvent</string><key>body</key><integer>7</integer></map>
                    <map><key>message</key><string>BodylessEvent</string></map>
                    <map><key>body</key><integer>9</integer></map>
                    <map><key>message</key><string>AnotherEvent</string><key>body</key><map /></map>
                    </array></map></llsd>
                    """);
                var diagnostic = await ExpectEventAsync<EventQueueDiagnosticEvent>(events, update => update.Code == "EventQueueMalformedEntries");
                Assert.Equal(1, diagnostic.Count);
                var future = await ExpectEventAsync<SimulatorEvent>(events, _ => true);
                Assert.Equal("FutureEvent", future.Message.Name);
                Assert.Equal(7, Assert.IsType<LibFopSLop.Protocol.LlsdXml.Scalar<int>>(future.Message.Body).Data);
                var bodyless = await ExpectEventAsync<SimulatorEvent>(events, _ => true);
                Assert.Equal("BodylessEvent", bodyless.Message.Name);
                Assert.IsType<LibFopSLop.Protocol.LlsdXml.Undefined>(bodyless.Message.Body);
                Assert.Equal("AnotherEvent", (await ExpectEventAsync<SimulatorEvent>(events, _ => true)).Message.Name);
                var second = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("string", second.Ack.Name.LocalName);
                Assert.Equal("cursor", second.Ack.Value);

                grid.Clock.Advance(TimeSpan.FromSeconds(11));
                second.Batch.SetException(new HttpRequestException(null, null, HttpStatusCode.BadGateway));
                var third = await grid.Polls.Reader.ReadAsync(token);
                Assert.Equal("string", third.Ack.Name.LocalName);
                Assert.Equal("cursor", third.Ack.Value);

                var logout = client.DisconnectAsync(token);
                await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                await third.Canceled.Task.WaitAsync(token);
                grid.Simulator.Send(MessageId.LogoutReply, 104, LogoutBody());
                Assert.Equal(LogoutOutcome.PeerConfirmed, await logout);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task DisplayNameChangeNeedsAReplyAndTheOtherSessionReceivesTheUpdate()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var setter = new NameGrid(GridFixture.Agent, "fixturebot");
            using var observer = new NameGrid(Guid.Parse("00000000-0000-0000-0000-000000000042"), "observer");
            await using var setterClient = setter.CreateClient();
            await using var observerClient = observer.CreateClient(enableDisplayNames: false);
            using var names = observerClient.Subscribe<DisplayNameUpdatedEvent>();
            await using var observerEvents = names.ReadAllAsync().GetAsyncEnumerator(token);
            try
            {
                await Task.WhenAll(setter.ConnectAsync(setterClient, token), observer.ConnectAsync(observerClient, token));
                var setterPoll = await setter.Polls.Reader.ReadAsync(token);
                var observerPoll = await observer.Polls.Reader.ReadAsync(token);
                var before = setterClient.Names.GetOwnAsync(token);
                Assert.False(before.IsCompleted);
                Assert.Equal("undef", setterPoll.Ack.Name.LocalName);
                Assert.Equal("undef", observerPoll.Ack.Name.LocalName);
                setterPoll.Batch.SetResult(Batch(11));
                observerPoll.Batch.SetResult(Batch(21));
                Assert.Equal("Old & Name", (await before).Name.DisplayName);

                var change = setterClient.Names.SetOwnAsync("Beep Boop", token);
                var post = await setter.Posts.Reader.ReadAsync(token);
                Assert.Equal(new[] { "Old & Name", "Beep Boop" }, post.Body.Descendants("string").Select(element => element.Value));
                Assert.Equal("display_name", post.Body.Descendants("key").Single().Value);
                Assert.Equal(DisplayNameChangeOutcome.AlreadyAttempted, (await setterClient.Names.SetOwnAsync("Another name", token)).Outcome);
                post.Response.SetResult();

                var nextSetterPoll = await setter.Polls.Reader.ReadAsync(token);
                var nextObserverPoll = await observer.Polls.Reader.ReadAsync(token);
                Assert.Equal("11", nextSetterPoll.Ack.Value);
                Assert.Equal("21", nextObserverPoll.Ack.Value);
                nextObserverPoll.Batch.SetResult(Batch(22, Update(setter.Agent)));

                var update = await ExpectEventAsync<DisplayNameUpdatedEvent>(observerEvents, _ => true);
                Assert.Equal(new AvatarDisplayNameUpdate("Old & Name", new AvatarDisplayName(setter.Agent, "fixturebot", "Beep Boop", null)), update.Update);
                Assert.False(change.IsCompleted);
                nextSetterPoll.Batch.SetResult(Batch(12, Reply(200)));
                Assert.Equal(new DisplayNameChangeResult(DisplayNameChangeOutcome.Confirmed, 200, "private server text"), await change);
                Assert.Equal(1, setter.PostCount);
                Assert.Equal(0, observer.PostCount);
            }
            finally
            {
                setter.Simulator.ClosePeer();
                observer.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData("Beep Boop", "2099-01-01T00:00:00Z", DisplayNameChangeOutcome.AlreadyCurrent)]
        [InlineData("Old", "2099-01-01T00:00:00Z", DisplayNameChangeOutcome.Cooldown)]
        [InlineData("Old", null, DisplayNameChangeOutcome.EligibilityUnknown)]
        public async Task DisplayNameWriteIsSkippedWhenPreflightBlocks(string oldName, string? nextUpdate, DisplayNameChangeOutcome outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot", oldName, nextUpdate);
            await using var client = grid.CreateClient();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                Assert.Equal(outcome, (await client.Names.SetOwnAsync("Beep Boop", token)).Outcome);
                Assert.Equal(0, grid.PostCount);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(409, DisplayNameChangeOutcome.Rejected)]
        [InlineData(null, DisplayNameChangeOutcome.Unconfirmed)]
        public async Task DisplayNameRejectionOrMissingReplyNeverResendsTheWrite(int? replyStatus, DisplayNameChangeOutcome outcome)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient();
            using var refreshed = client.Subscribe<DisplayNameRefreshedEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                (await grid.Polls.Reader.ReadAsync(token)).Batch.SetResult(Batch(1));
                var change = client.Names.SetOwnAsync("Beep Boop", token);
                var post = await grid.Posts.Reader.ReadAsync(token);
                var lookupsBefore = grid.Lookups;
                var poll = await grid.Polls.Reader.ReadAsync(token);
                if (replyStatus is { } status)
                {
                    poll.Batch.SetResult(Batch(2, Reply(status)));
                    // The next poll proves the actor consumed the reply before the POST completed.
                    await grid.Polls.Reader.ReadAsync(token);
                    Assert.False(change.IsCompleted);
                }

                post.Response.SetResult();
                if (replyStatus is null)
                {
                    grid.Clock.Advance(TimeSpan.FromSeconds(45));
                }

                var result = await change;
                Assert.Equal(outcome, result.Outcome);
                Assert.Equal(replyStatus, result.Status);
                Assert.Equal(replyStatus == 409 ? "private server text" : null, result.Reason);
                if (replyStatus == 409)
                {
                    // The conflict flushes the stale name and re-requests it, exactly once.
                    await using var reader = refreshed.ReadAllAsync(token).GetAsyncEnumerator(token);
                    Assert.True(await reader.MoveNextAsync());
                    Assert.Equal("fixturebot", reader.Current.Name.Username);
                    Assert.Equal(lookupsBefore + 1, grid.Lookups);
                }

                Assert.Equal(DisplayNameChangeOutcome.AlreadyAttempted, (await client.Names.SetOwnAsync("Beep Boop", token)).Outcome);
                Assert.Equal(1, grid.PostCount);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static string Batch(int id, string events = "")
        {
            return $"<llsd><map><key>id</key><integer>{id}</integer><key>events</key><array>{events}</array></map></llsd>";
        }

        private static string Reply(int status)
        {
            return $"""
            <map><key>message</key><string>SetDisplayNameReply</string><key>body</key><map>
                <key>status</key><integer>{status}</integer><key>reason</key><string>private server text</string>
            </map></map>
            """;
        }

        private static string Update(Guid agent)
        {
            return $"""
            <map><key>message</key><string>DisplayNameUpdate</string><key>body</key><map>
                <key>agent_id</key><uuid>{agent:D}</uuid><key>old_display_name</key><string>Old &amp; Name</string>
                <key>agent</key><map><key>username</key><string>fixturebot</string><key>display_name</key><string>Beep Boop</string></map>
            </map></map>
            """;
        }

        private sealed record NamePoll(XElement Ack, TaskCompletionSource<string> Batch, TaskCompletionSource Canceled);
        private sealed record NameWrite(XElement Body, TaskCompletionSource Response);

        private sealed class NameGrid : IDisposable
        {
            private readonly GridHttp _http;
            private int _postCount;
            private int _preferencePosts;
            private int _seedRequests;
            private int _futureRequests;
            private int _lookupCount;

            public NameGrid(Guid agent, string username, string oldName = "Old &amp; Name", string? next = "2000-01-01T00:00:00+00:00Z", ViewerBenefits? benefits = null)
            {
                Agent = agent;
                Benefits = benefits;
                _http = new GridHttp(new StubHttpHandler(async (request, token) =>
                {
                    switch (request.RequestUri!.AbsolutePath)
                    {
                        case "/poll":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            var poll = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                            Assert.Equal("done", poll.Descendants("key").Last().Value);
                            Assert.Equal("false", poll.Descendants("boolean").Single().Value);
                            var batch = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                            var canceled = NewSignal();
                            await Polls.Writer.WriteAsync(new(poll.Descendants("key").First().ElementsAfterSelf().First(), batch, canceled), token);
                            try
                            {
                                return GridFixture.Ok(await batch.Task.WaitAsync(token));
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                canceled.TrySetResult();
                                throw;
                            }
                            catch (HttpRequestException error) when (error.StatusCode is not null)
                            {
                                return new HttpResponseMessage(error.StatusCode.Value);
                            }
                        case "/future/child":
                            Assert.Equal(HttpMethod.Put, request.Method);
                            Assert.Equal("?mode=test", request.RequestUri.Query);
                            Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType?.MediaType);
                            Assert.Equal("fixture payload", await request.Content.ReadAsStringAsync(token));
                            return GridFixture.Ok("ok");
                        case "/future":
                            Assert.Equal(HttpMethod.Get, request.Method);
                            Interlocked.Increment(ref _futureRequests);
                            return _futureRequests <= FailFutureRequests
                                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                                : GridFixture.Ok("ok");
                        case "/future-expired":
                            return new HttpResponseMessage(HttpStatusCode.NotFound);
                        case "/group-members":
                            var groupMemberHandler = GroupMemberHandler ?? throw new InvalidOperationException("No group member handler.");
                            return await groupMemberHandler(request, token);
                        case "/group-api":
                            var groupApiHandler = GroupApiHandler ?? throw new InvalidOperationException("No group API handler.");
                            return await groupApiHandler(request, token);
                        case "/friendship":
                            var friendshipHandler = FriendshipHandler ?? throw new InvalidOperationException("No friendship handler.");
                            return await friendshipHandler(request, token);
                        case "/offline":
                            var offlineHandler = OfflineMessagesHandler ?? throw new InvalidOperationException("No offline message handler.");
                            return await offlineHandler(request, token);
                        case "/user-report":
                            var reportHandler = UserReportHandler ?? throw new InvalidOperationException("No user report handler.");
                            return await reportHandler(request, token);
                        case "/classified-stats":
                            var statsHandler = ClassifiedStatsHandler ?? throw new InvalidOperationException("No classified stats handler.");
                            return await statsHandler(request, token);
                        case "/classified-track":
                            var trackHandler = ClassifiedTrackingHandler ?? throw new InvalidOperationException("No classified tracking handler.");
                            return await trackHandler(request, token);
                        case "/experience-update":
                            var experienceUpdateHandler = ExperienceUpdateHandler ?? throw new InvalidOperationException("No experience update handler.");
                            return await experienceUpdateHandler(request, token);
                        case "/task-inventory":
                            var taskHandler = TaskInventoryHandler ?? throw new InvalidOperationException("No task inventory handler.");
                            return await taskHandler(request, token);
                        case "/object-physics":
                            var physicsHandler = ObjectPhysicsHandler ?? throw new InvalidOperationException("No object physics handler.");
                            return await physicsHandler(request, token);
                        case "/asset-upload":
                        case "/asset-upload-binary":
                            var assetHandler = AssetUploadHandler ?? throw new InvalidOperationException("No asset upload handler.");
                            return await assetHandler(request, token);
                        case var inventoryPath when inventoryPath.StartsWith("/inventory/", StringComparison.Ordinal) == true:
                            var inventoryHandler = InventoryHandler ?? throw new InvalidOperationException("No inventory handler.");
                            return await inventoryHandler(request, token);
                        case "/profile-image":
                        case "/profile-image-upload":
                        case "/profile-image-redirected":
                        case "/profile-image-upload-redirect":
                        case "/profile-image-upload-final":
                            var imageHandler = ProfileImageHandler ?? throw new InvalidOperationException("No profile image handler.");
                            return await imageHandler(request, token);
                        case "/modify-material":
                        case "/object-media":
                        case "/object-media-navigate":
                            var mediaHandler = ObjectMediaHandler ?? throw new InvalidOperationException("No object media handler.");
                            return await mediaHandler(request, token);
                        case "/environment":
                            var environmentHandler = EnvironmentHandler ?? throw new InvalidOperationException("No environment handler.");
                            return await environmentHandler(request, token);
                        case "/legacy-environment":
                            var legacyEnvironmentHandler = LegacyEnvironmentHandler ?? throw new InvalidOperationException("No legacy environment handler.");
                            return await legacyEnvironmentHandler(request, token);
                        case "/sim-features":
                            var featuresHandler = SimulatorFeaturesHandler ?? throw new InvalidOperationException("No simulator features handler.");
                            return await featuresHandler(request, token);
                        case "/script-definitions":
                            var definitionsHandler = ScriptDefinitionsHandler ?? throw new InvalidOperationException("No script definitions handler.");
                            return await definitionsHandler(request, token);
                        case "/lsl-syntax":
                            var syntaxHandler = LslSyntaxHandler ?? throw new InvalidOperationException("No LSL syntax handler.");
                            return await syntaxHandler(request, token);
                        case "/task-create":
                            var createHandler = TaskCreateHandler ?? throw new InvalidOperationException("No task creation handler.");
                            return await createHandler(request, token);
                        case "/script-update":
                        case "/script-uploader":
                            var uploadHandler = ScriptUploadHandler ?? throw new InvalidOperationException("No script upload handler.");
                            return await uploadHandler(request, token);
                        case "/picker/":
                            var searchHandler = ResidentSearchHandler ?? throw new InvalidOperationException("No resident search handler.");
                            return await searchHandler(request, token);
                        case var profilePath when profilePath.StartsWith("/profile/", StringComparison.Ordinal) == true:
                            var profileHandler = ResidentProfileHandler ?? throw new InvalidOperationException("No resident profile handler.");
                            return await profileHandler(request, token);
                        case "/preferences":
                            if (PreferencesHandler is not null)
                            {
                                return await PreferencesHandler(request, token);
                            }
                            Assert.Equal(HttpMethod.Post, request.Method);
                            Interlocked.Increment(ref _preferencePosts);
                            Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                            var preferences = XElement.Parse(await request.Content.ReadAsStringAsync(token));
                            Assert.Equal("hover_height", preferences.Element("map")?.Element("key")?.Value);
                            Assert.Equal(0d, (double?)preferences.Element("map")?.Element("real"));
                            return GridFixture.Ok("");
                        case "/lookup":
                            if (LookupHandler is not null)
                            {
                                return await LookupHandler(request, token);
                            }

                            Assert.Equal(HttpMethod.Get, request.Method);
                            Assert.Equal($"?ids={agent:D}", request.RequestUri.Query);
                            Interlocked.Increment(ref _lookupCount);
                            var eligibility = next is null ? "" : $"<key>display_name_next_update</key><date>{next}</date>";
                            return GridFixture.Ok($"""
                                <llsd><map><key>agents</key><array><map><key>id</key><string>{agent:D}</string>
                                <key>username</key><string>{username}</string><key>display_name</key><string>{oldName}</string>
                                {eligibility}</map></array></map></llsd>
                                """);
                        case "/conference":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            var conferenceBody = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                            var conferenceResponse = NewSignal();
                            await ConferencePosts.Writer.WriteAsync(new(conferenceBody, conferenceResponse), token);
                            await conferenceResponse.Task.WaitAsync(token);
                            if (ConferenceFailureStatus is { } conferenceFailure)
                            {
                                return new HttpResponseMessage(conferenceFailure);
                            }

                            return GridFixture.Ok(ConferenceReplyBody);
                        case "/set":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            Interlocked.Increment(ref _postCount);
                            var body = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                            var response = NewSignal();
                            await Posts.Writer.WriteAsync(new(body, response), token);
                            await response.Task.WaitAsync(token);
                            return GridFixture.Ok("");
                        default:
                            Assert.Equal(GridFixture.Seed, request.RequestUri);
                            Interlocked.Increment(ref _seedRequests);
                            if (_seedRequests == FailSeedRequestNumber)
                            {
                                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                            }

                            var names = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                            Assert.Equal(RegionCapabilities.ViewerSeedNames.Append("FutureCapability"), names.Descendants("string").Select(element => element.Value));
                            var taskCapability = TaskInventoryHandler is null ? "" : "<key>RequestTaskInventory</key><uri>https://example.invalid/task-inventory</uri>";
                            var createCapability = TaskCreateHandler is null ? "" : "<key>CreateTaskInventoryItem</key><uri>https://example.invalid/task-create</uri>";
                            var uploadCapability = ScriptUploadHandler is null ? "" : "<key>UpdateScriptTask</key><uri>https://example.invalid/script-update</uri>";
                            var searchCapability = ResidentSearchHandler is null ? "" : "<key>AvatarPickerSearch</key><uri>https://example.invalid/picker</uri>";
                            var profileCapability = ResidentProfileHandler is null ? "" : "<key>AgentProfile</key><uri>https://example.invalid/profile</uri>";
                            var physicsCapability = ObjectPhysicsHandler is null ? "" : "<key>GetObjectPhysicsData</key><uri>https://example.invalid/object-physics</uri>";
                            var featuresCapability = SimulatorFeaturesHandler is null ? "" : "<key>SimulatorFeatures</key><uri>https://example.invalid/sim-features</uri>";
                            var definitionsCapability = ScriptDefinitionsHandler is null ? "" : "<key>ScriptDefinitions</key><uri>https://example.invalid/script-definitions</uri>";
                            var syntaxCapability = LslSyntaxHandler is null ? "" : "<key>LSLSyntax</key><uri>https://example.invalid/lsl-syntax</uri>";
                            var environmentCapability = EnvironmentHandler is null ? "" : "<key>ExtEnvironment</key><uri>https://example.invalid/environment</uri>";
                            var legacyEnvironmentCapability = LegacyEnvironmentHandler is null ? "" : "<key>EnvironmentSettings</key><uri>https://example.invalid/legacy-environment</uri>";
                            var mediaCapability = ObjectMediaHandler is null ? "" : "<key>ObjectMedia</key><uri>https://example.invalid/object-media</uri><key>ObjectMediaNavigate</key><uri>https://example.invalid/object-media-navigate</uri><key>ModifyMaterialParams</key><uri>https://example.invalid/modify-material</uri>";
                            var imageCapability = ProfileImageHandler is null ? "" : "<key>UploadAgentProfileImage</key><uri>https://example.invalid/profile-image</uri>";
                            var assetUploadCapability = AssetUploadHandler is null ? "" : "<key>NewFileAgentInventory</key><uri>https://example.invalid/asset-upload</uri>";
                            var inventoryCapability = InventoryHandler is null ? "" : "<key>InventoryAPIv3</key><uri>https://example.invalid/inventory</uri>";
                            var groupMemberCapability = GroupMemberHandler is null ? "" : "<key>GroupMemberData</key><uri>https://example.invalid/group-members</uri>";
                            var groupApiCapability = GroupApiHandler is null ? "" : "<key>GroupAPIv1</key><uri>https://example.invalid/group-api</uri>";
                            var friendshipCapability = FriendshipHandler is null ? "" : "<key>AcceptFriendship</key><uri>https://example.invalid/friendship</uri><key>DeclineFriendship</key><uri>https://example.invalid/friendship</uri>";
                            var offlineFriendshipCapability = FriendshipHandler is null ? "<key>AcceptFriendship</key><uri>https://example.invalid/friendship</uri>" : "";
                            var offlineCapability = OfflineMessagesHandler is null ? "" : $"<key>ReadOfflineMsgs</key><uri>https://example.invalid/offline</uri><key>AcceptGroupInvite</key><uri>https://example.invalid/group-invite</uri>{offlineFriendshipCapability}";
                            var userReportCapability = UserReportHandler is null ? "" : "<key>SendUserReport</key><uri>https://example.invalid/user-report</uri>";
                            var classifiedStatsCapability = ClassifiedStatsHandler is null ? "" : "<key>SearchStatRequest</key><uri>https://example.invalid/classified-stats</uri>";
                            var classifiedTrackingCapability = ClassifiedTrackingHandler is null ? "" : "<key>SearchStatTracking</key><uri>https://example.invalid/classified-track</uri>";
                            var experienceUpdateCapability = ExperienceUpdateHandler is null ? "" : "<key>UpdateExperience</key><uri>https://example.invalid/experience-update</uri>";
                            return GridFixture.Ok($"""
                                <llsd><map><key>EventQueueGet</key><string>https://example.invalid/poll</string>
                                <key>GetDisplayNames</key><uri>https://example.invalid/lookup</uri>
                                <key>SetDisplayName</key><string>https://example.invalid/set</string>
                                <key>ChatSessionRequest</key><uri>https://example.invalid/conference</uri>
                                <key>AgentPreferences</key><uri>https://example.invalid/preferences</uri>
                                <key>FutureCapability</key><uri>https://example.invalid/future</uri>
                                {taskCapability}
                                {createCapability}
                                {uploadCapability}
                                {searchCapability}
                                {profileCapability}
                                {physicsCapability}
                                {featuresCapability}
                                {definitionsCapability}
                                {syntaxCapability}
                                {environmentCapability}
                                {legacyEnvironmentCapability}
                                {mediaCapability}
                                {imageCapability}
                                {assetUploadCapability}
                                {inventoryCapability}
                                {groupMemberCapability}
                                {groupApiCapability}
                                {friendshipCapability}
                                {offlineCapability}
                                {userReportCapability}
                                {classifiedStatsCapability}
                                {classifiedTrackingCapability}
                                {experienceUpdateCapability}
                                <key>InsecureCapability</key><uri>http://example.invalid/insecure</uri></map></llsd>
                                """);
                    }
                }));
            }

            private IDatagramTransport OpenTransport(IPEndPoint endpoint)
            {
                return endpoint.Equals(NeighborEndPoint) ? Neighbor : Simulator;
            }

            public Guid Agent { get; }
            public ViewerBenefits? Benefits { get; }
            public SimulatorFixture Simulator { get; } = new();
            public SimulatorFixture Neighbor { get; } = new();
            public IPEndPoint NeighborEndPoint { get; } = new(IPAddress.Loopback, 9100);
            public ManualClock Clock { get; } = new();
            public Channel<NamePoll> Polls { get; } = Channel.CreateUnbounded<NamePoll>();
            public Channel<NameWrite> Posts { get; } = Channel.CreateUnbounded<NameWrite>();
            public Channel<NameWrite> ConferencePosts { get; } = Channel.CreateUnbounded<NameWrite>();
            public int PostCount => Volatile.Read(ref _postCount);
            public int PreferencePosts => Volatile.Read(ref _preferencePosts);
            public int SeedRequests => Volatile.Read(ref _seedRequests);
            public int FutureRequests => Volatile.Read(ref _futureRequests);
            public int Lookups => Volatile.Read(ref _lookupCount);
            public int FailFutureRequests { get; set; }
            public int FailSeedRequestNumber { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? GroupMemberHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? GroupApiHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? FriendshipHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? OfflineMessagesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? UserReportHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ClassifiedStatsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ClassifiedTrackingHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ExperienceUpdateHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LookupHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TaskInventoryHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TaskCreateHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ScriptUploadHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ResidentSearchHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ResidentProfileHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ObjectPhysicsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SimulatorFeaturesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ScriptDefinitionsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LslSyntaxHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PreferencesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? EnvironmentHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LegacyEnvironmentHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ObjectMediaHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ProfileImageHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AssetUploadHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? InventoryHandler { get; set; }
            /// <summary>Per-account mute cache directory; null disables the on-disk cache in tests.</summary>
            public string? MuteCacheDirectory { get; set; }
            /// <summary>Status returned for ChatSessionRequest posts; null returns 200 with <see cref="ConferenceReplyBody"/>.</summary>
            public System.Net.HttpStatusCode? ConferenceFailureStatus { get; set; }
            public string ConferenceReplyBody { get; set; } = "";

            public SecondLifeClient CreateClient(bool enableDisplayNames = true, bool receiveSimulatorEvents = false, LoginData? login = null)
            {
                return new(new SessionServices(
                    (_, _, _, _) => Task.FromResult(login ?? new LoginData(Agent, GridFixture.Session, GridFixture.CircuitCode,
                        GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed) { Benefits = Benefits }), _http.GrantSeedAsync, OpenTransport, Clock, _http,
                    enableDisplayNames, receiveSimulatorEvents, ["FutureCapability"], MuteCacheDirectory: MuteCacheDirectory));
            }

            /// <summary>Removes the viewer's five-second media retry wait from offline tests.</summary>
            public void UseImmediateCapabilityRetry()
            {
                _http.DelayAsync = static (_, _) => Task.CompletedTask;
            }

            public async Task ConnectAsync(SecondLifeClient client, CancellationToken token, byte simAccess = 0)
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await Simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                Simulator.Ack(100, opener.Sequence);
                await Simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                // Include the RegionInfo2 region id so region-scoped revokes have a target, as on the live grid.
                var handshakeBody = new byte[207 + 16];
                handshakeBody[4] = simAccess; // RegionFlags U32, SimAccess U8
                GridFixture.RegionId.TryWriteBytes(handshakeBody.AsSpan(207), bigEndian: true, out _);
                Simulator.Send(MessageId.RegionHandshake, 101, handshakeBody);
                var handshake = await Simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                Simulator.Send(MessageId.AgentMovementComplete, 102, MovementBody(Agent));
                Simulator.Ack(103, handshake.Sequence);
                await connecting.WaitAsync(token);
            }

            public void Dispose()
            {
                _http.Dispose();
            }
        }
    }
}

using System.Buffers.Binary;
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
                var response = await client.Capabilities.SendAsync("FutureCapability", HttpMethod.Put, token, "fixture payload"u8.ToArray(), "application/octet-stream", "child?mode=test");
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
                Assert.Equal(update.Update.Name, observerClient.Names.FindLastDisplayName(update.Update.Name.AgentId));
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
            private int _terminatingPolls;
            private int _futureRequests;
            private int _neighborMediaRequests;
            private int _neighborFeatureRequests;
            private int _neighborModifyRegionRequests;
            private int _neighborTaskInventoryRequests;
            private int _neighborNotecardUploadRequests;
            private int _lookupCount;

            /// <summary>The neighbour task inventory's current notecard asset; the uploader advances it.</summary>
            public Guid NeighborTaskAsset { get; set; }

            /// <summary>The asset the neighbour uploader reports and installs in the task inventory.</summary>
            public Guid NeighborNewAsset { get; set; }

            /// <summary>The notecard body the neighbour UpdateNotecardTaskInventory uploader received.</summary>
            public byte[]? NeighborUploadedBytes { get; private set; }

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
                            if (poll.Descendants("boolean").Single().Value == "true")
                            {
                                // Ends the agent's queue for good, so nothing may send it; counted so tests can assert that.
                                Interlocked.Increment(ref _terminatingPolls);
                                return GridFixture.Ok("<llsd><undef /></llsd>");
                            }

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
                        case "/user-report-screenshot":
                            var reportScreenshotHandler = UserReportScreenshotHandler
                                ?? throw new InvalidOperationException("No user report screenshot handler.");
                            return await reportScreenshotHandler(request, token);
                        case "/abuse-screenshot-uploader":
                            var abuseScreenshotUploaderHandler = AbuseScreenshotUploaderHandler
                                ?? throw new InvalidOperationException("No abuse screenshot uploader handler.");
                            return await abuseScreenshotUploaderHandler(request, token);
                        case "/classified-stats":
                            var statsHandler = ClassifiedStatsHandler ?? throw new InvalidOperationException("No classified stats handler.");
                            return await statsHandler(request, token);
                        case "/remote-parcel":
                            var parcelHandler = ParcelHandler ?? throw new InvalidOperationException("No parcel handler.");
                            return await parcelHandler(request, token);
                        case "/classified-track":
                            var trackHandler = ClassifiedTrackingHandler ?? throw new InvalidOperationException("No classified tracking handler.");
                            return await trackHandler(request, token);
                        case "/experience-update":
                            var experienceUpdateHandler = ExperienceUpdateHandler ?? throw new InvalidOperationException("No experience update handler.");
                            return await experienceUpdateHandler(request, token);
                        case "/experience-preferences":
                            var experiencePreferencesHandler = ExperiencePreferencesHandler ?? throw new InvalidOperationException("No experience preferences handler.");
                            return await experiencePreferencesHandler(request, token);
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
                        case var marketplacePath when marketplacePath.StartsWith("/marketplace", StringComparison.Ordinal) == true:
                            var marketplaceHandler = DirectDeliveryHandler ?? throw new InvalidOperationException("No DirectDelivery handler.");
                            return await marketplaceHandler(request, token);
                        case "/viewer-asset/":
                            var viewerAssetHandler = ViewerAssetHandler ?? throw new InvalidOperationException("No viewer asset handler.");
                            return await viewerAssetHandler(request, token);
                        case "/legacy-inventory":
                            var legacyInventoryHandler = LegacyInventoryHandler ?? throw new InvalidOperationException("No legacy inventory handler.");
                            return await legacyInventoryHandler(request, token);
                        case "/legacy-library":
                            var legacyLibraryHandler = LegacyLibraryHandler ?? throw new InvalidOperationException("No legacy library handler.");
                            return await legacyLibraryHandler(request, token);
                        case "/legacy-inventory-folders":
                            var legacyInventoryFolderHandler = LegacyInventoryFolderHandler
                                ?? throw new InvalidOperationException("No legacy inventory folder handler.");
                            return await legacyInventoryFolderHandler(request, token);
                        case "/legacy-library-folders":
                            var legacyLibraryFolderHandler = LegacyLibraryFolderHandler
                                ?? throw new InvalidOperationException("No legacy library folder handler.");
                            return await legacyLibraryFolderHandler(request, token);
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
                        case "/parcel-properties":
                            var parcelUpdateHandler = ParcelPropertiesUpdateHandler
                                ?? throw new InvalidOperationException("No parcel update handler.");
                            return await parcelUpdateHandler(request, token);
                        case "/interest-list":
                            var interestListHandler = InterestListHandler
                                ?? throw new InvalidOperationException("No interest list handler.");
                            return await interestListHandler(request, token);
                        case "/dispatch-region-info":
                            var dispatchRegionInfoHandler = DispatchRegionInfoHandler
                                ?? throw new InvalidOperationException("No dispatch region info handler.");
                            return await dispatchRegionInfoHandler(request, token);
                        case "/estate-change-info":
                            var estateChangeInfoHandler = EstateChangeInfoHandler
                                ?? throw new InvalidOperationException("No estate change info handler.");
                            return await estateChangeInfoHandler(request, token);
                        case "/estate-access":
                            var estateAccessHandler = EstateAccessHandler
                                ?? throw new InvalidOperationException("No estate access handler.");
                            return await estateAccessHandler(request, token);
                        case "/region-schedule":
                            var regionScheduleHandler = RegionScheduleHandler
                                ?? throw new InvalidOperationException("No region schedule handler.");
                            return await regionScheduleHandler(request, token);
                        case "/sim-console-async":
                            var simConsoleAsyncHandler = SimConsoleAsyncHandler
                                ?? throw new InvalidOperationException("No async sim console handler.");
                            return await simConsoleAsyncHandler(request, token);
                        case "/sim-console":
                            var simConsoleHandler = SimConsoleHandler
                                ?? throw new InvalidOperationException("No sim console handler.");
                            return await simConsoleHandler(request, token);
                        case "/get-metadata":
                            var getMetadataHandler = GetMetadataHandler
                                ?? throw new InvalidOperationException("No get metadata handler.");
                            return await getMetadataHandler(request, token);
                        case "/create-inventory-category":
                            var createInventoryCategoryHandler = CreateInventoryCategoryHandler
                                ?? throw new InvalidOperationException("No create inventory category handler.");
                            return await createInventoryCategoryHandler(request, token);
                        case "/copy-inventory-from-notecard":
                            var copyInventoryFromNotecardHandler = CopyInventoryFromNotecardHandler
                                ?? throw new InvalidOperationException("No copy inventory from notecard handler.");
                            return await copyInventoryFromNotecardHandler(request, token);
                        case "/inventory-thumbnail":
                            var inventoryThumbnailHandler = InventoryThumbnailUploadHandler
                                ?? throw new InvalidOperationException("No inventory thumbnail handler.");
                            return await inventoryThumbnailHandler(request, token);
                        case "/thumbnail-uploader":
                            var thumbnailUploaderHandler = ThumbnailUploaderHandler
                                ?? throw new InvalidOperationException("No thumbnail uploader handler.");
                            return await thumbnailUploaderHandler(request, token);
                        case "/attachment-resources":
                            var attachmentResourcesHandler = AttachmentResourcesHandler
                                ?? throw new InvalidOperationException("No attachment resources handler.");
                            return await attachmentResourcesHandler(request, token);
                        case "/avatar-render-info":
                            var avatarRenderInfoHandler = AvatarRenderInfoHandler
                                ?? throw new InvalidOperationException("No avatar render info handler.");
                            return await avatarRenderInfoHandler(request, token);
                        case "/character-properties":
                            var characterPropertiesHandler = CharacterPropertiesHandler
                                ?? throw new InvalidOperationException("No character properties handler.");
                            return await characterPropertiesHandler(request, token);
                        case "/agent-state":
                            var agentStateHandler = AgentStateHandler
                                ?? throw new InvalidOperationException("No agent state handler.");
                            return await agentStateHandler(request, token);
                        case "/region-objects":
                            var regionObjectsHandler = RegionObjectsHandler
                                ?? throw new InvalidOperationException("No region objects handler.");
                            return await regionObjectsHandler(request, token);
                        case "/object-navmesh-properties":
                            var objectNavMeshPropertiesHandler = ObjectNavMeshPropertiesHandler
                                ?? throw new InvalidOperationException("No object navmesh properties handler.");
                            return await objectNavMeshPropertiesHandler(request, token);
                        case "/terrain-navmesh-properties":
                            var terrainNavMeshPropertiesHandler = TerrainNavMeshPropertiesHandler
                                ?? throw new InvalidOperationException("No terrain navmesh properties handler.");
                            return await terrainNavMeshPropertiesHandler(request, token);
                        case "/navmesh-generation-status":
                            var navMeshGenerationStatusHandler = NavMeshGenerationStatusHandler
                                ?? throw new InvalidOperationException("No navmesh generation status handler.");
                            return await navMeshGenerationStatusHandler(request, token);
                        case "/render-materials":
                            var renderMaterialsHandler = RenderMaterialsHandler
                                ?? throw new InvalidOperationException("No render materials handler.");
                            return await renderMaterialsHandler(request, token);
                        case "/send-postcard":
                            var sendPostcardHandler = SendPostcardHandler
                                ?? throw new InvalidOperationException("No send postcard handler.");
                            return await sendPostcardHandler(request, token);
                        case "/postcard-uploader":
                            var postcardUploaderHandler = PostcardUploaderHandler
                                ?? throw new InvalidOperationException("No postcard uploader handler.");
                            return await postcardUploaderHandler(request, token);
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
                        case "/neighbor-seed":
                            // EstablishAgentCommunication's child seed. EventQueueGet keeps the child poll
                            // alive; the media grants let ObjectMedia resolve through the owning region.
                            Assert.Equal(HttpMethod.Post, request.Method);
                            return GridFixture.Ok(
                                """
                                <llsd><map><key>EventQueueGet</key><string>https://example.invalid/neighbor-poll</string>
                                <key>ObjectMedia</key><uri>https://example.invalid/neighbor-media</uri>
                                <key>ObjectMediaNavigate</key><uri>https://example.invalid/neighbor-media</uri>
                                <key>SimulatorFeatures</key><uri>https://example.invalid/neighbor-features</uri>
                                <key>ExtEnvironment</key><uri>https://example.invalid/neighbor-environment</uri>
                                <key>ModifyRegion</key><uri>https://example.invalid/neighbor-modify-region</uri>
                                <key>RenderMaterials</key><uri>https://example.invalid/neighbor-render-materials</uri>
                                <key>RequestTaskInventory</key><uri>https://example.invalid/neighbor-task-inventory</uri>
                                <key>GetMetadata</key><uri>https://example.invalid/neighbor-metadata</uri>
                                <key>UpdateNotecardTaskInventory</key><uri>https://example.invalid/neighbor-note</uri></map></llsd>
                                """);
                        case "/neighbor-task-inventory":
                            // The owning region's RequestTaskInventory: a task notecard item whose asset
                            // changes after the uploader completes.
                            Assert.Equal(HttpMethod.Get, request.Method);
                            Interlocked.Increment(ref _neighborTaskInventoryRequests);
                            return GridFixture.Ok(NotecardInventoryXml(
                                NotecardItemMap(s_notecardTask, s_objectId, NeighborTaskAsset)));
                        case "/neighbor-metadata":
                            // The active region grants no GetMetadata at all.
                            Assert.Equal(HttpMethod.Post, request.Method);
                            return GridFixture.Ok($"<llsd><map><key>experience</key><uuid>{GridFixture.Session:D}</uuid></map></llsd>");
                        case "/neighbor-note":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            Interlocked.Increment(ref _neighborNotecardUploadRequests);
                            return GridFixture.Ok(
                                """<llsd><map><key>state</key><string>upload</string><key>uploader</key><uri>https://example.invalid/neighbor-uploader</uri></map></llsd>""");
                        case "/neighbor-uploader":
                            NeighborUploadedBytes = await request.Content!.ReadAsByteArrayAsync(token);
                            NeighborTaskAsset = NeighborNewAsset;
                            return GridFixture.Ok(
                                $"<llsd><map><key>state</key><string>complete</string><key>new_asset</key><uuid>{NeighborNewAsset:D}</uuid></map></llsd>");
                        case "/neighbor-render-materials":
                            return await (NeighborRenderMaterialsHandler ?? throw new InvalidOperationException("No handler for the neighbour's materials.")).Invoke(request, token);
                        case "/neighbor-modify-region":
                            Assert.Equal(HttpMethod.Get, request.Method);
                            Interlocked.Increment(ref _neighborModifyRegionRequests);
                            return GridFixture.Ok(
                                """
                                <llsd><map><key>success</key><boolean>true</boolean>
                                <key>overrides</key><array><map/><map/><map/><map/></array></map></llsd>
                                """);
                        case "/neighbor-environment":
                            Assert.Equal(HttpMethod.Get, request.Method);
                            return GridFixture.Ok(
                                """
                                <llsd><map><key>environment</key><map>
                                <key>name</key><string>Neighbour Environment</string>
                                <key>is_default</key><boolean>false</boolean>
                                </map></map></llsd>
                                """);
                        case "/neighbor-media":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            Interlocked.Increment(ref _neighborMediaRequests);
                            return GridFixture.Ok(ObjectMediaDocument(s_objectId, 1, ("https://example.invalid/neighbour", false, [])));
                        case "/neighbor-features":
                            Assert.Equal(HttpMethod.Get, request.Method);
                            Interlocked.Increment(ref _neighborFeatureRequests);
                            return GridFixture.Ok(
                                """
                                <llsd><map><key>AvatarHoverHeightEnabled</key><boolean>true</boolean>
                                <key>PhysicsShapeTypes</key><array><string>Convex</string><string>None</string></array>
                                <key>MaxMaterialsPerTransaction</key><integer>37</integer></map></llsd>
                                """);
                        case "/neighbor-poll":
                            Assert.Equal(HttpMethod.Post, request.Method);
                            var neighborPoll = XElement.Parse(await request.Content!.ReadAsStringAsync(token));
                            Assert.Equal("done", neighborPoll.Descendants("key").Last().Value);
                            Assert.Equal("false", neighborPoll.Descendants("boolean").Single().Value);
                            var neighborBatch = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                            var neighborCanceled = NewSignal();
                            await NeighborPolls.Writer.WriteAsync(
                                new(neighborPoll.Descendants("key").First().ElementsAfterSelf().First(), neighborBatch, neighborCanceled), token);
                            try
                            {
                                return GridFixture.Ok(await neighborBatch.Task.WaitAsync(token));
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                neighborCanceled.TrySetResult();
                                throw;
                            }
                        default:
                            Assert.Equal(GridFixture.Seed, request.RequestUri);
                            Interlocked.Increment(ref _seedRequests);
                            if (IsSeedGone)
                            {
                                return new HttpResponseMessage(HttpStatusCode.NotFound);
                            }

                            if (_seedRequests == FailSeedRequestNumber || FailEverySeedRequest)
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
                            var parcelUpdateCapability = ParcelPropertiesUpdateHandler is null ? "" : "<key>ParcelPropertiesUpdate</key><uri>https://example.invalid/parcel-properties</uri>";
                            var interestListCapability = InterestListHandler is null ? "" : "<key>InterestList</key><uri>https://example.invalid/interest-list</uri>";
                            var dispatchRegionInfoCapability = DispatchRegionInfoHandler is null ? "" : "<key>DispatchRegionInfo</key><uri>https://example.invalid/dispatch-region-info</uri>";
                            var estateChangeInfoCapability = EstateChangeInfoHandler is null ? "" : "<key>EstateChangeInfo</key><uri>https://example.invalid/estate-change-info</uri>";
                            var estateAccessCapability = EstateAccessHandler is null ? "" : "<key>EstateAccess</key><uri>https://example.invalid/estate-access</uri>";
                            var regionScheduleCapability = RegionScheduleHandler is null ? "" : "<key>RegionSchedule</key><uri>https://example.invalid/region-schedule</uri>";
                            var simConsoleCapability = (SimConsoleAsyncHandler is null ? "" : "<key>SimConsoleAsync</key><uri>https://example.invalid/sim-console-async</uri>")
                                + (SimConsoleHandler is null ? "" : "<key>SimConsole</key><uri>https://example.invalid/sim-console</uri>");
                            var getMetadataCapability = GetMetadataHandler is null ? "" : "<key>GetMetadata</key><uri>https://example.invalid/get-metadata</uri>";
                            var createInventoryCategoryCapability = CreateInventoryCategoryHandler is null ? "" : "<key>CreateInventoryCategory</key><uri>https://example.invalid/create-inventory-category</uri>";
                            var copyInventoryFromNotecardCapability = CopyInventoryFromNotecardHandler is null ? "" : "<key>CopyInventoryFromNotecard</key><uri>https://example.invalid/copy-inventory-from-notecard</uri>";
                            var inventoryThumbnailCapability = InventoryThumbnailUploadHandler is null ? "" : "<key>InventoryThumbnailUpload</key><uri>https://example.invalid/inventory-thumbnail</uri>";
                            var attachmentResourcesCapability = AttachmentResourcesHandler is null ? "" : "<key>AttachmentResources</key><uri>https://example.invalid/attachment-resources</uri>";
                            var avatarRenderInfoCapability = AvatarRenderInfoHandler is null ? "" : "<key>AvatarRenderInfo</key><uri>https://example.invalid/avatar-render-info</uri>";
                            var characterPropertiesCapability = CharacterPropertiesHandler is null ? "" : "<key>CharacterProperties</key><uri>https://example.invalid/character-properties</uri>";
                            var agentStateCapability = AgentStateHandler is null ? "" : "<key>AgentState</key><uri>https://example.invalid/agent-state</uri>";
                            var regionObjectsCapability = RegionObjectsHandler is null ? "" : "<key>RegionObjects</key><uri>https://example.invalid/region-objects</uri>";
                            var objectNavMeshPropertiesCapability = ObjectNavMeshPropertiesHandler is null ? "" : "<key>ObjectNavMeshProperties</key><uri>https://example.invalid/object-navmesh-properties</uri>";
                            var terrainNavMeshPropertiesCapability = TerrainNavMeshPropertiesHandler is null ? "" : "<key>TerrainNavMeshProperties</key><uri>https://example.invalid/terrain-navmesh-properties</uri>";
                            var navMeshGenerationStatusCapability = NavMeshGenerationStatusHandler is null ? "" : "<key>NavMeshGenerationStatus</key><uri>https://example.invalid/navmesh-generation-status</uri>";
                            var renderMaterialsCapability = RenderMaterialsHandler is null ? "" : "<key>RenderMaterials</key><uri>https://example.invalid/render-materials</uri>";
                            var sendPostcardCapability = SendPostcardHandler is null ? "" : "<key>SendPostcard</key><uri>https://example.invalid/send-postcard</uri>";
                            var imageCapability = ProfileImageHandler is null ? "" : "<key>UploadAgentProfileImage</key><uri>https://example.invalid/profile-image</uri>";
                            var assetUploadCapability = AssetUploadHandler is null ? "" : "<key>NewFileAgentInventory</key><uri>https://example.invalid/asset-upload</uri>";
                            var inventoryCapability = InventoryHandler is null || _seedRequests == SeedRequestWithoutInventory ? "" : "<key>InventoryAPIv3</key><uri>https://example.invalid/inventory</uri>";
                            var legacyInventoryCapability = LegacyInventoryHandler is null ? "" : "<key>FetchInventory2</key><uri>https://example.invalid/legacy-inventory</uri>";
                            var legacyLibraryCapability = LegacyLibraryHandler is null ? "" : "<key>FetchLib2</key><uri>https://example.invalid/legacy-library</uri>";
                            var legacyInventoryFolderCapability = LegacyInventoryFolderHandler is null ? "" : "<key>FetchInventoryDescendents2</key><uri>https://example.invalid/legacy-inventory-folders</uri>";
                            var legacyLibraryFolderCapability = LegacyLibraryFolderHandler is null ? "" : "<key>FetchLibDescendents2</key><uri>https://example.invalid/legacy-library-folders</uri>";
                            var viewerAssetCapability = ViewerAssetHandler is null ? "" : "<key>ViewerAsset</key><uri>https://example.invalid/viewer-asset</uri>";
                            var directDeliveryCapability = DirectDeliveryHandler is null ? "" : "<key>DirectDelivery</key><uri>https://example.invalid/marketplace</uri>";
                            var groupMemberCapability = GroupMemberHandler is null ? "" : "<key>GroupMemberData</key><uri>https://example.invalid/group-members</uri>";
                            var groupApiCapability = GroupApiHandler is null ? "" : "<key>GroupAPIv1</key><uri>https://example.invalid/group-api</uri>";
                            var friendshipCapability = FriendshipHandler is null ? "" : "<key>AcceptFriendship</key><uri>https://example.invalid/friendship</uri><key>DeclineFriendship</key><uri>https://example.invalid/friendship</uri>";
                            var offlineFriendshipCapability = FriendshipHandler is null ? "<key>AcceptFriendship</key><uri>https://example.invalid/friendship</uri>" : "";
                            var offlineCapability = OfflineMessagesHandler is null ? "" : $"<key>ReadOfflineMsgs</key><uri>https://example.invalid/offline</uri><key>AcceptGroupInvite</key><uri>https://example.invalid/group-invite</uri>{offlineFriendshipCapability}";
                            var userReportCapability = UserReportHandler is null ? "" : "<key>SendUserReport</key><uri>https://example.invalid/user-report</uri>";
                            var userReportScreenshotCapability = UserReportScreenshotHandler is null ? "" : "<key>SendUserReportWithScreenshot</key><uri>https://example.invalid/user-report-screenshot</uri>";
                            var classifiedStatsCapability = ClassifiedStatsHandler is null ? "" : "<key>SearchStatRequest</key><uri>https://example.invalid/classified-stats</uri>";
                            var classifiedTrackingCapability = ClassifiedTrackingHandler is null ? "" : "<key>SearchStatTracking</key><uri>https://example.invalid/classified-track</uri>";
                            var parcelCapability = ParcelHandler is null ? "" : "<key>RemoteParcelRequest</key><uri>https://example.invalid/remote-parcel</uri>";
                            var experienceUpdateCapability = ExperienceUpdateHandler is null ? "" : "<key>UpdateExperience</key><uri>https://example.invalid/experience-update</uri>";
                            var experiencePreferencesCapability = ExperiencePreferencesHandler is null ? "" : "<key>ExperiencePreferences</key><uri>https://example.invalid/experience-preferences</uri>";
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
                                {parcelUpdateCapability}
                                {interestListCapability}
                                {dispatchRegionInfoCapability}
                                {estateChangeInfoCapability}
                                {estateAccessCapability}
                                {regionScheduleCapability}
                                {simConsoleCapability}
                                {getMetadataCapability}
                                {createInventoryCategoryCapability}
                                {copyInventoryFromNotecardCapability}
                                {inventoryThumbnailCapability}
                                {attachmentResourcesCapability}
                                {avatarRenderInfoCapability}
                                {characterPropertiesCapability}
                                {agentStateCapability}
                                {regionObjectsCapability}
                                {objectNavMeshPropertiesCapability}
                                {terrainNavMeshPropertiesCapability}
                                {navMeshGenerationStatusCapability}
                                {renderMaterialsCapability}
                                {sendPostcardCapability}
                                {imageCapability}
                                {assetUploadCapability}
                                {inventoryCapability}
                                {legacyInventoryCapability}
                                {legacyLibraryCapability}
                                {legacyInventoryFolderCapability}
                                {legacyLibraryFolderCapability}
                                {viewerAssetCapability}
                                {directDeliveryCapability}
                                {groupMemberCapability}
                                {groupApiCapability}
                                {friendshipCapability}
                                {offlineCapability}
                                {userReportCapability}
                                {userReportScreenshotCapability}
                                {classifiedStatsCapability}
                                {classifiedTrackingCapability}{parcelCapability}
                                {experienceUpdateCapability}
                                {experiencePreferencesCapability}
                                <key>InsecureCapability</key><uri>http://example.invalid/insecure</uri></map></llsd>
                                """);
                    }
                }));
            }

            private IDatagramTransport OpenTransport(IPEndPoint endpoint)
            {
                if (NextSimulators.TryDequeue(out var next))
                {
                    return next;
                }

                return endpoint.Equals(NeighborEndPoint) ? Neighbor : Simulator;
            }

            /// <summary>Simulators that answer the next connections, whatever address those go to.</summary>
            public System.Collections.Concurrent.ConcurrentQueue<SimulatorFixture> NextSimulators { get; } = new();

            public Guid Agent { get; }
            public ViewerBenefits? Benefits { get; }
            public SimulatorFixture Simulator { get; } = new();
            public SimulatorFixture Neighbor { get; } = new();
            public IPEndPoint NeighborEndPoint { get; } = new(IPAddress.Loopback, 9100);
            public ManualClock Clock { get; } = new();
            public Channel<NamePoll> Polls { get; } = Channel.CreateUnbounded<NamePoll>();
            public Channel<NamePoll> NeighborPolls { get; } = Channel.CreateUnbounded<NamePoll>();
            public Channel<NameWrite> Posts { get; } = Channel.CreateUnbounded<NameWrite>();
            public Channel<NameWrite> ConferencePosts { get; } = Channel.CreateUnbounded<NameWrite>();
            public int PostCount => Volatile.Read(ref _postCount);
            public int PreferencePosts => Volatile.Read(ref _preferencePosts);
            public int SeedRequests => Volatile.Read(ref _seedRequests);
            public int TerminatingPolls => Volatile.Read(ref _terminatingPolls);
            public int FutureRequests => Volatile.Read(ref _futureRequests);
            public int NeighborMediaRequests => Volatile.Read(ref _neighborMediaRequests);
            public int NeighborFeatureRequests => Volatile.Read(ref _neighborFeatureRequests);
            public int NeighborModifyRegionRequests => Volatile.Read(ref _neighborModifyRegionRequests);
            public int NeighborTaskInventoryRequests => Volatile.Read(ref _neighborTaskInventoryRequests);
            public int NeighborNotecardUploadRequests => Volatile.Read(ref _neighborNotecardUploadRequests);
            public int Lookups => Volatile.Read(ref _lookupCount);
            public int FailFutureRequests { get; set; }
            public int FailSeedRequestNumber { get; set; }
            public bool IsSeedGone { get; set; }
            public bool FailEverySeedRequest { get; set; }

            /// <summary>The seed request answered without InventoryAPIv3, as a simulator can right after a handover.</summary>
            public int SeedRequestWithoutInventory { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? GroupMemberHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? GroupApiHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? FriendshipHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? OfflineMessagesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? UserReportHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? UserReportScreenshotHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AbuseScreenshotUploaderHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ClassifiedStatsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ClassifiedTrackingHandler { get; set; }

            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ParcelHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ExperienceUpdateHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ExperiencePreferencesHandler { get; set; }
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
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ParcelPropertiesUpdateHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? InterestListHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? DispatchRegionInfoHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? EstateChangeInfoHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? EstateAccessHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? RegionScheduleHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SimConsoleAsyncHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SimConsoleHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? GetMetadataHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? CreateInventoryCategoryHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? CopyInventoryFromNotecardHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? InventoryThumbnailUploadHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ThumbnailUploaderHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AttachmentResourcesHandler { get; set; }

            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AvatarRenderInfoHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? CharacterPropertiesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AgentStateHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? RegionObjectsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ObjectNavMeshPropertiesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? TerrainNavMeshPropertiesHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? NavMeshGenerationStatusHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? RenderMaterialsHandler { get; set; }

            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? NeighborRenderMaterialsHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendPostcardHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? PostcardUploaderHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ProfileImageHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? AssetUploadHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? InventoryHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LegacyInventoryHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LegacyLibraryHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LegacyInventoryFolderHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? LegacyLibraryFolderHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ViewerAssetHandler { get; set; }
            public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? DirectDeliveryHandler { get; set; }
            /// <summary>Per-account mute cache directory; null disables the on-disk cache in tests.</summary>
            public string? MuteCacheDirectory { get; set; }
            /// <summary>As the viewer has it: what scripts ask waits for the list of what is blocked.</summary>
            public bool HoldQuestionsUntilMutesAreKnown { get; set; }
            /// <summary>Status returned for ChatSessionRequest posts; null returns 200 with <see cref="ConferenceReplyBody"/>.</summary>
            public System.Net.HttpStatusCode? ConferenceFailureStatus { get; set; }
            public string ConferenceReplyBody { get; set; } = "";

            /// <summary>The RegionHandshakeReply body the client sent during the last connect.</summary>
            public Packet? LastHandshakeReply { get; private set; }

            public SecondLifeClient CreateClient(bool enableDisplayNames = true, bool receiveSimulatorEvents = false, LoginData? login = null,
                bool autoAcceptConferenceInvitations = false, bool autoFetchConferenceHistory = false,
                IAgentPreferencesStore? agentPreferencesStore = null, int maximumNeighborRegions = 8,
                IObjectCacheStore? objectCache = null)
            {
                return new(new SessionServices(
                    (_, _, _, _) => Task.FromResult(
                        login ?? new LoginData(Agent, GridFixture.Session, GridFixture.CircuitCode, GridFixture.Simulator, GridFixture.RegionHandle, GridFixture.Seed)
                        {
                            Benefits = Benefits,
                            SecureSession = GridFixture.SecureSession,
                        }
                    ),
                    _http.GrantSeedAsync,
                    OpenTransport,
                    Clock,
                    _http,
                    enableDisplayNames,
                    receiveSimulatorEvents,
                    ["FutureCapability"],
                    MuteCacheDirectory: MuteCacheDirectory,
                    AutoAcceptConferenceInvitations: autoAcceptConferenceInvitations,
                    AutoFetchConferenceHistory: autoFetchConferenceHistory,
                    AgentPreferencesStore: agentPreferencesStore,
                    MaximumNeighborRegions: maximumNeighborRegions,
                    ObjectCache: objectCache,
                    HoldQuestionsUntilMutesAreKnown: HoldQuestionsUntilMutesAreKnown
                ));
            }

            /// <summary>Removes the viewer's five-second media retry wait from offline tests.</summary>
            public void UseImmediateCapabilityRetry()
            {
                _http.DelayAsync = static (_, _) => Task.CompletedTask;
            }

            public async Task ConnectAsync(SecondLifeClient client, CancellationToken token, byte simAccess = 0,
                uint regionFlags = 0, bool estateManager = false, Guid? simOwner = null)
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                var opener = await Simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                Simulator.Ack(100, opener.Sequence);
                await Simulator.ExpectAsync(MessageId.CompleteAgentMovement, token);
                // Include the RegionInfo2 region id so region-scoped revokes have a target, as on the live grid.
                var handshakeBody = new byte[207 + 16];
                BinaryPrimitives.WriteUInt32LittleEndian(handshakeBody, regionFlags);
                handshakeBody[4] = simAccess; // RegionFlags U32, SimAccess U8, empty SimName, SimOwner UUID, IsEstateManager
                if (simOwner is { } owner)
                {
                    owner.TryWriteBytes(handshakeBody.AsSpan(6), bigEndian: true, out _);
                }

                handshakeBody[22] = estateManager ? (byte)1 : (byte)0;
                GridFixture.RegionId.TryWriteBytes(handshakeBody.AsSpan(207), bigEndian: true, out _);
                Simulator.Send(MessageId.RegionHandshake, 101, handshakeBody);
                var handshake = await Simulator.ExpectAsync(MessageId.RegionHandshakeReply, token);
                LastHandshakeReply = handshake;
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

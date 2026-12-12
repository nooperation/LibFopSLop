using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        // Mirrors the legacy region document the live grid returned for Sandbox Island.
        private const string EnvironmentDocument = """
            <llsd><map><key>environment</key><map>
            <key>name</key><string>Region (legacy)</string>
            <key>env_version</key><integer>1</integer>
            <key>is_default</key><boolean>false</boolean>
            <key>parcel_id</key><integer>-1</integer>
            <key>day_length</key><integer>14400</integer>
            <key>day_offset</key><integer>57600</integer>
            <key>flags</key><integer>0</integer>
            <key>track_altitudes</key><array><real>1000</real><real>2000</real><real>3000</real></array>
            <key>day_cycle</key><map>
            <key>name</key><string>Region (legacy)</string>
            <key>type</key><string>daycycle</string>
            <key>tracks</key><array>
            <array><map><key>key_keyframe</key><real>0</real><key>key_name</key><string>water0</string></map></array>
            <array>
            <map><key>key_keyframe</key><real>0</real><key>key_name</key><string>skyA</string></map>
            <map><key>key_keyframe</key><real>0.5</real><key>key_name</key><string>skyB</string></map>
            </array>
            </array>
            <key>frames</key><map>
            <key>water0</key><map><key>type</key><string>water</string></map>
            <key>skyA</key><map><key>type</key><string>sky</string><key>asset_id</key><string>11111111-2222-3333-4444-555555555555</string></map>
            <key>skyB</key><map><key>type</key><string>sky</string></map>
            </map>
            </map>
            </map></map></llsd>
            """;

        [Fact]
        public async Task RegionEnvironmentIsReadThroughTheCapabilityAndPublished()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.EnvironmentHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/environment", request.RequestUri!.AbsolutePath);
                Assert.Equal(string.Empty, request.RequestUri.Query);
                return Task.FromResult(GridFixture.Ok(EnvironmentDocument));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var received = client.Subscribe<EnvironmentSettingsReceivedEvent>();
            await using var reader = received.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var settings = await client.Environment.GetRegionAsync(token);
                Assert.Equal("Region (legacy)", settings.Name);
                Assert.Equal(1, settings.EnvironmentVersion);
                Assert.False(settings.IsDefault);
                Assert.Equal(-1, settings.ParcelId);
                Assert.Equal(14400, settings.DayLength);
                Assert.Equal(57600, settings.DayOffset);
                Assert.Equal(new[] { 1000d, 2000d, 3000d }, settings.TrackAltitudes);
                Assert.Equal(2, settings.Tracks.Count);
                Assert.Equal(3, settings.FrameCount);
                var water = Assert.Single(settings.Tracks[0].Keyframes);
                Assert.Equal("water", water.Type);
                Assert.Equal(0, water.Position);
                var sky = settings.Tracks[1].Keyframes;
                Assert.Equal(2, sky.Count);
                Assert.Equal("sky", sky[0].Type);
                Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), sky[0].AssetId);
                Assert.Equal(0.5, sky[1].Position);
                Assert.Null(sky[1].AssetId);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(settings, reader.Current.Settings);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ExternalSkyFrameAssetsAreResolvedThroughViewerAsset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var skyAssetId = Guid.Parse("11111111-2222-3333-4444-555555555555");
            grid.EnvironmentHandler = (_, _) => Task.FromResult(GridFixture.Ok(EnvironmentDocument));
            grid.ViewerAssetHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"?settings_id={skyAssetId:D}", request.RequestUri!.Query);
                var notation = "<? llsd/notation ?>\n{'type':'sky','name':'Resolved','sun_rotation':[r0,r0,r0,r1],'sunlight_color':[r1,r1,r1],'legacy_haze':{'blue_horizon':[r0.2,r0.2,r0.2],'blue_density':[r0.3,r0.3,r0.3]}}";
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(Encoding.UTF8.GetBytes(notation)),
                });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var settings = await client.Environment.GetRegionAsync(token);
                var resolved = Assert.IsType<LlsdXml.Map>(settings.Frames["skyA"]);
                Assert.True(resolved.Entries.ContainsKey("sun_rotation"));
                Assert.Equal("Resolved", ((LlsdXml.Scalar<string>)resolved.Entries["name"]).Data);
                var sky = settings.Tracks[1].Keyframes;
                Assert.Equal("sky", sky[0].Type);
                Assert.Equal(skyAssetId, sky[0].AssetId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionWithoutInlineDayCycleLoadsTheDefaultDayCycleAsset()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.EnvironmentHandler = (_, _) => Task.FromResult(GridFixture.Ok(
                "<llsd><map><key>environment</key><map><key>is_default</key><boolean>true</boolean></map></map></llsd>"));
            var requested = Guid.Empty;
            grid.ViewerAssetHandler = (request, _) =>
            {
                var query = request.RequestUri!.Query;
                requested = Guid.Parse(query["?settings_id=".Length..]);
                var notation = """
                    <? llsd/notation ?>
                    {'type':'daycycle','name':'Default','track_altitudes':[r1000,r2000,r3000],'tracks':[[{'key_name':'water0','key_keyframe':r0}],[{'key_name':'sky0','key_keyframe':r0}]],'frames':{'water0':{'type':'water','water_fog_color':[r0.02,r0.15,r0.25],'water_fog_density':r10},'sky0':{'type':'sky','sun_rotation':[r0,r0,r0,r1],'sunlight_color':[r1,r1,r1],'legacy_haze':{'blue_horizon':[r0.2,r0.2,r0.2],'blue_density':[r0.3,r0.3,r0.3]}}}}
                    """;
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(Encoding.UTF8.GetBytes(notation)),
                });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var settings = await client.Environment.GetRegionAsync(token);
                Assert.Equal(Guid.Parse("5646d39e-d3d7-6aff-ed71-30fc87d64a91"), requested);
                // A document without a day cycle has no authoritative day length; the viewer's
                // LLSettingsDay defaults apply (llsettingsdaycycle.cpp:108-112).
                Assert.Equal(14400, settings.DayLength);
                Assert.Equal(57600, settings.DayOffset);
                Assert.Equal(2, settings.Tracks.Count);
                Assert.True(settings.Frames.ContainsKey("sky0"));
                Assert.True(settings.Frames.ContainsKey("water0"));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ParcelEnvironmentAddsTheParcelQueryAndRejectsNegativeIds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            string? query = null;
            grid.EnvironmentHandler = (request, _) =>
            {
                query = request.RequestUri!.Query;
                return Task.FromResult(GridFixture.Ok(EnvironmentDocument));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.Environment.GetParcelAsync(-1, token));
                var settings = await client.Environment.GetParcelAsync(42, token);
                Assert.Equal("?parcelid=42", query);
                Assert.Equal(2, settings.Tracks.Count);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EnvironmentFailuresBecomeTypedCodes()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.EnvironmentHandler = (_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<EnvironmentException>(() => client.Environment.GetRegionAsync(token));
                Assert.Equal("ExtEnvironmentRefused", error.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void EnvironmentParserRejectsNonMapsAndMissingEnvelopes()
        {
            Assert.Throws<GridException>(() => EnvironmentSettings.Read(new LlsdXml.Array(Array.Empty<LlsdXml.Value>())));
            var document = System.Xml.Linq.XDocument.Parse(EnvironmentDocument);
            var value = LlsdXml.Read(document);
            var settings = EnvironmentSettings.Read(((LlsdXml.Map)value).Entries["environment"]);
            Assert.Equal(14400, settings.DayLength);
        }

        [Fact]
        public async Task EnvironmentPushesArePublishedFromReliableGenericMessages()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var experience = Guid.Parse("33333333-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EnvironmentPushReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                // The grid sends LLSD notation (typed numbers with i/r prefixes, u-prefixed UUIDs).
                var payload = """{'action':'PushFullEnvironment','action_data':{'transition_time':r2.5,'asset_id':u11111111-2222-3333-4444-555555555555}}""";
                var body = GenericMessageBody("PushExpEnvironment", [payload, "Sky Object", "Fixture Parcel"], experience);
                grid.Simulator.Send(MessageId.GenericMessage, 105, body, PacketFlags.Reliable);
                var push = await ExpectEventAsync<EnvironmentPushReceivedEvent>(reader, item => item.ObjectName == "Sky Object");
                Assert.Equal("Fixture Parcel", push.ParcelName);
                Assert.Equal(experience, push.ExperienceId);
                Assert.Equal(3, push.Parameters.Count);
                // The payload is LLSD notation with action/action_data (llenvironment.cpp:2455-2490).
                Assert.Equal(EnvironmentPushAction.PushFullEnvironment, push.Action);
                Assert.Equal(2.5, push.TransitionSeconds, 5);
                Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), push.AssetId);
                Assert.Null(push.Settings);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task PartialEnvironmentPushCarriesTheSkyAndWaterSettings()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var experience = Guid.Parse("33333333-2222-3333-4444-555555555555");
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<EnvironmentPushReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var payload = """{'action':'PushPartialEnvironment','action_data':{'transition_time':r0.5,'settings':{'sky':{'type':'sky','sun_rotation':[r0,r0,r0,r1]},'water':{'type':'water','water_fog_color':[r0.02,r0.15,r0.25]}}}}""";
                var body = GenericMessageBody("PushExpEnvironment", [payload, "Sky Object", "Fixture Parcel"], experience);
                grid.Simulator.Send(MessageId.GenericMessage, 106, body, PacketFlags.Reliable);
                var push = await ExpectEventAsync<EnvironmentPushReceivedEvent>(reader, item => item.ObjectName == "Sky Object");
                Assert.Equal(EnvironmentPushAction.PushPartialEnvironment, push.Action);
                Assert.Equal(0.5, push.TransitionSeconds, 5);
                Assert.Null(push.AssetId);
                var settings = Assert.IsType<LlsdXml.Map>(push.Settings);
                Assert.True(settings.Entries.ContainsKey("sky"));
                Assert.True(settings.Entries.ContainsKey("water"));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ExperiencePreferenceChangesArePublishedForTheEnvironmentPump()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            var experience = Guid.Parse("44444444-3333-2222-1111-000000000000");
            grid.ExperiencePreferencesHandler = (request, _) =>
            {
                // PUT answers the resulting lists (blocked); DELETE answers an empty map, which the
                // client maps to the default "Forget" preference.
                var body = request.Method == HttpMethod.Delete
                    ? "<llsd><map/></llsd>"
                    : "<llsd><map><key>blocked</key><array><uuid>" + experience.ToString("D") + "</uuid></array></map></llsd>";
                return Task.FromResult(GridFixture.Ok(body));
            };
            try
            {
                await grid.ConnectAsync(client, token);
                using var events = client.Subscribe<ExperiencePermissionChangedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                // The viewer clears a blocked experience's pushed environment instantly and a forgotten
                // one over one second (llenvironment.cpp:2612-2621), so the applied permission must be
                // published when the preference changes.
                Assert.Equal("Block", await client.Experiences.SetPreferenceAsync(experience, "Block", token));
                var blocked = await ExpectEventAsync<ExperiencePermissionChangedEvent>(reader, item => item.ExperienceId == experience);
                Assert.Equal("Block", blocked.Permission);

                Assert.Equal("Forget", await client.Experiences.ForgetPreferenceAsync(experience, token));
                var forgotten = await ExpectEventAsync<ExperiencePermissionChangedEvent>(reader, item => item.Permission == "Forget");
                Assert.Equal(experience, forgotten.ExperienceId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EnvironmentWritePostsTheViewerBodyAndQuery()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var method = HttpMethod.Get;
            string? query = null;
            System.Xml.Linq.XElement? body = null;
            grid.EnvironmentHandler = async (request, ct) =>
            {
                method = request.Method;
                query = request.RequestUri!.Query;
                body = System.Xml.Linq.XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                return GridFixture.Ok("""
                    <llsd><map><key>success</key><boolean>true</boolean><key>environment</key><map>
                    <key>day_hash</key><integer>77</integer><key>day_names</key><array><string>a</string><string>b</string></array>
                    </map></map></llsd>
                    """);
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var asset = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
                var update = new GridHttp.EnvironmentUpdate(100, 200, [10, 20, 30], null, asset, "Cycle", 1);
                var result = await client.Environment.UpdateParcelAsync(42, update, trackNo: 1, cancellationToken: token);
                Assert.True(result.Success);
                Assert.Equal("?parcelid=42&trackno=1", query);
                Assert.Equal(HttpMethod.Put, method);
                Assert.NotNull(body);
                var environment = Assert.Single(body!.Descendants("key"), key => key.Value == "environment").ElementsAfterSelf().First();
                Assert.Equal(new[] { "day_length", "day_offset", "day_asset", "day_name", "flags" }, environment.Descendants("key").Select(key => key.Value));
                Assert.Equal(77, result.Settings?.DayHash);
                Assert.Equal(new[] { "a", "b" }, result.Settings?.DayNames);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EnvironmentResetDeletesTheAddressedTrack()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var method = HttpMethod.Get;
            string? query = null;
            grid.EnvironmentHandler = (request, _) =>
            {
                method = request.Method;
                query = request.RequestUri!.Query;
                return Task.FromResult(GridFixture.Ok("<llsd><map><key>success</key><boolean>true</boolean></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var result = await client.Environment.ResetRegionAsync(trackNo: 1, cancellationToken: token);
                Assert.True(result.Success);
                Assert.Null(result.Settings);
                Assert.Equal(HttpMethod.Delete, method);
                Assert.Equal("?trackno=1", query);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void EnvironmentParserAppliesTheViewerDefaults()
        {
            var value = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("<llsd><map><key>day_hash</key><integer>5</integer><key>day_names</key><string>Only</string></map></llsd>"));
            var settings = EnvironmentSettings.Read(value, currentDayLength: 123, currentDayOffset: 456);
            Assert.True(settings.IsDefault);
            Assert.Equal(-1, settings.EnvironmentVersion);
            Assert.Equal(123, settings.DayLength);
            Assert.Equal(456, settings.DayOffset);
            Assert.Equal(5, settings.DayHash);
            Assert.Equal(new[] { "Only" }, settings.DayNames);

            var cycle = LlsdXml.Read(System.Xml.Linq.XDocument.Parse("<llsd><map><key>day_cycle</key><map><key>tracks</key><array /></map></map></llsd>"));
            var withCycle = EnvironmentSettings.Read(cycle);
            Assert.Equal(-1, withCycle.DayLength);
            Assert.Equal(-1, withCycle.DayOffset);
        }

        [Fact]
        public async Task LegacyEnvironmentIsReadAndWrongRegionsAreRejected()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var region = GridFixture.RegionId;
            var returnedRegion = GridFixture.RegionId;
            grid.LegacyEnvironmentHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/legacy-environment", request.RequestUri!.AbsolutePath);
                return Task.FromResult(GridFixture.Ok(
                    $"<llsd><map><key>content</key><array><map><key>regionID</key><uuid>{returnedRegion:D}</uuid></map>" +
                    "<array><array><real>0</real><string>preset</string></array></array>" +
                    "<map><key>preset</key><map /></map>" +
                    "<map><key>waterFogDensity</key><real>2</real></map></array></map></llsd>"));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var received = client.Subscribe<LegacyEnvironmentReceivedEvent>();
            using var fallbacks = client.Subscribe<LegacyEnvironmentFallbackEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                var legacy = await client.Environment.GetLegacyAsync(token);
                Assert.NotNull(legacy);
                Assert.Equal(region, legacy!.RegionId);
                Assert.True(legacy.MatchesRegion);
                Assert.Equal(4, legacy.Entries.Count);
                // [region info, day cycle, sky presets, water] (llenvironment.cpp:2304-2331).
                Assert.IsType<LlsdXml.Array>(legacy.DayCycle);
                Assert.IsType<LlsdXml.Map>(legacy.Sky);
                Assert.IsType<LlsdXml.Map>(legacy.Water);
                await using var reader = received.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Same(legacy, reader.Current.Settings);

                // A document naming another region is reported but not applied (llwlhandlers.cpp:97-145).
                returnedRegion = Guid.Parse("99999999-1111-2222-3333-444444444444");
                Assert.Null(await client.Environment.GetLegacyAsync(token));
                await using var fallbackReader = fallbacks.ReadAllAsync(token).GetAsyncEnumerator(token);
                var wrong = await ExpectEventAsync<LegacyEnvironmentFallbackEvent>(fallbackReader, item => item.Code == "EnvironmentSettingsWrongRegion");
                Assert.Equal("EnvironmentSettingsWrongRegion", wrong.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyEnvironmentFallsBackWhenNotGranted()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var fallback = client.Subscribe<LegacyEnvironmentFallbackEvent>();
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Null(await client.Environment.GetLegacyAsync(token));
                await using var reader = fallback.ReadAllAsync(token).GetAsyncEnumerator(token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal("EnvironmentSettingsNotGranted", reader.Current.Code);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task LegacyEnvironmentParserChecksTheRegionIdentity()
        {
            var token = TestContext.Current.CancellationToken;
            var region = Guid.Parse("77777777-1111-2222-3333-444444444444");
            var other = Guid.Parse("88888888-1111-2222-3333-444444444444");
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["EnvironmentSettings"] = new("https://example.invalid/legacy") });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><map><key>content</key><array><map><key>regionID</key><uuid>{region:D}</uuid></map></array></map></llsd>"))));

            Assert.True((await http.GetLegacyEnvironmentAsync(grants, region, token)).MatchesRegion);
            Assert.False((await http.GetLegacyEnvironmentAsync(grants, other, token)).MatchesRegion);
            Assert.True((await http.GetLegacyEnvironmentAsync(grants, null, token)).MatchesRegion);

            // Second Life returns the legacy content array as the whole body; the viewer's adapter wraps it.
            using var bareHttp = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(GridFixture.Ok(
                $"<llsd><array><map><key>regionID</key><uuid>{region:D}</uuid></map><map><key>water</key><integer>1</integer></map></array></llsd>"))));
            var bare = await bareHttp.GetLegacyEnvironmentAsync(grants, region, token);
            Assert.True(bare.MatchesRegion);
            Assert.Equal(2, bare.Entries.Count);
        }

        [Fact]
        public void LegacyEnvironmentDocumentConvertsIntoTheRenderedDayCycle()
        {
            var region = Guid.Parse("77777777-1111-2222-3333-444444444444");
            var normalMap = Guid.Parse("822ded49-9a6c-f61c-cb89-6df54f42cdf4");
            // Mirrors the live Sandbox Island document: [region info, day cycle array, sky preset map,
            // water map] (llenvironment.cpp:2304-2331).
            var document = LlsdXml.Read(System.Xml.Linq.XDocument.Parse(
                $"<llsd><array><map><key>regionID</key><uuid>{region:D}</uuid></map>" +
                "<array>" +
                "<array><real>0</real><string>dawn</string></array>" +
                "<array><real>0.5</real><string>noon</string></array>" +
                "</array>" +
                "<map>" +
                "<key>dawn</key><map>" +
                "<key>east_angle</key><real>0</real><key>sun_angle</key><real>-1.5707963</real>" +
                "<key>cloud_color</key><array><real>0.22</real><real>0.22</real><real>0.22</real><real>1</real></array>" +
                "<key>cloud_scale</key><array><real>0.42</real><real>0</real><real>0</real><real>1</real></array>" +
                "<key>cloud_scroll_rate</key><array><real>10</real><real>10.011</real></array>" +
                "<key>enable_cloud_scroll</key><array><boolean>false</boolean><boolean>true</boolean></array>" +
                "<key>blue_density</key><array><real>0.45</real><real>0.45</real><real>0.45</real><real>1</real></array>" +
                "<key>blue_horizon</key><array><real>0.24</real><real>0.24</real><real>0.24</real><real>1</real></array>" +
                "<key>haze_density</key><array><real>4</real><real>0</real><real>0</real><real>1</real></array>" +
                "<key>star_brightness</key><real>2</real>" +
                "<key>sunlight_color</key><array><real>0.35</real><real>0.36</real><real>0.66</real><real>0.22</real></array>" +
                "</map>" +
                "<key>noon</key><map>" +
                "<key>east_angle</key><real>1.5707963</real><key>sun_angle</key><real>1.5707963</real>" +
                "<key>star_brightness</key><real>0.5</real>" +
                "</map>" +
                "</map>" +
                "<map>" +
                "<key>waterFogColor</key><array><real>0.0157</real><real>0.149</real><real>0.251</real><real>1</real></array>" +
                "<key>waterFogDensity</key><real>10</real>" +
                "<key>underWaterFogMod</key><real>0.25</real>" +
                "<key>fresnelOffset</key><real>0.5</real><key>fresnelScale</key><real>0.4</real>" +
                "<key>normalMap</key><uuid>" + normalMap.ToString("D") + "</uuid>" +
                "<key>scaleAbove</key><real>0.03</real><key>scaleBelow</key><real>0.2</real>" +
                "<key>wave1Dir</key><array><real>1.05</real><real>-0.42</real></array>" +
                "</map></array></llsd>"));
            var entries = Assert.IsType<LlsdXml.Array>(document).Items;
            var legacy = new GridHttp.LegacyEnvironmentSettings(region, true, entries[1], entries[2], entries[3], entries);

            var settings = EnvironmentSettings.FromLegacy(legacy);
            Assert.NotNull(settings);
            Assert.Equal("Region (legacy)", settings!.Name);
            Assert.False(settings.IsDefault);
            Assert.Equal(region, settings.RegionId);
            Assert.Equal(14400, settings.DayLength);
            Assert.Equal(57600, settings.DayOffset);
            Assert.Equal(new[] { 0d, 10001d, 10002d }, settings.TrackAltitudes);
            Assert.Equal(2, settings.Tracks.Count);

            var waterKeyframe = Assert.Single(settings.Tracks[0].Keyframes);
            Assert.Equal("water", waterKeyframe.Type);
            Assert.Equal("water:", waterKeyframe.KeyName);
            var water = Assert.IsType<LlsdXml.Map>(settings.Frames["water:"]);
            Assert.Equal("water", ((LlsdXml.Scalar<string>)water.Entries["type"]).Data);
            Assert.Equal(10, ReadReal(water, "water_fog_density"));
            Assert.Equal(0.2, ReadReal(water, "scale_below"));
            Assert.Equal(new[] { 0.0157, 0.149, 0.251 }, ReadReals(water, "water_fog_color"));
            Assert.Equal(normalMap, ((LlsdXml.Scalar<Guid>)water.Entries["normal_map"]).Data);

            var sky = settings.Tracks[1].Keyframes;
            Assert.Equal(2, sky.Count);
            Assert.Equal("sky", sky[0].Type);
            Assert.Equal("sky:dawn", sky[0].KeyName);
            Assert.Equal(0, sky[0].Position);
            Assert.Equal("sky:noon", sky[1].KeyName);
            Assert.Equal(0.5, sky[1].Position);

            var dawn = Assert.IsType<LlsdXml.Map>(settings.Frames["sky:dawn"]);
            // The legacy star amount is scaled into the EEP range (llsettingssky.cpp:1064-1068).
            Assert.Equal(500, ReadReal(dawn, "star_brightness"));
            var haze = Assert.IsType<LlsdXml.Map>(dawn.Entries["legacy_haze"]);
            Assert.Equal(4, ReadReal(haze, "haze_density"));
            Assert.Equal(new[] { 0.24, 0.24, 0.24 }, ReadReals(haze, "blue_horizon"));
            // Legacy scroll rates are rebased on (10, 10) and gated per axis (llsettingssky.cpp:1024-1040).
            var scroll = ReadReals(dawn, "cloud_scroll_rate");
            Assert.Equal(0, scroll[0]);
            Assert.Equal(0.011, scroll[1], 4);
            // The legacy sun angle points the dawn sun straight down and the noon sun straight up.
            var dawnSun = ReadQuaternion(dawn, "sun_rotation");
            Assert.Equal(new System.Numerics.Vector3(0, 0, -1), System.Numerics.Vector3.Normalize(
                System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, dawnSun)), new VectorComparer());
            var noon = Assert.IsType<LlsdXml.Map>(settings.Frames["sky:noon"]);
            var noonSun = ReadQuaternion(noon, "sun_rotation");
            Assert.Equal(new System.Numerics.Vector3(0, 0, 1), System.Numerics.Vector3.Normalize(
                System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, noonSun)), new VectorComparer());

            // A document naming another region is never applied.
            Assert.Null(EnvironmentSettings.FromLegacy(legacy with { MatchesRegion = false }));
        }

        private static double ReadReal(LlsdXml.Map map, string key)
        {
            return ((LlsdXml.Scalar<double>)map.Entries[key]).Data;
        }

        private static double[] ReadReals(LlsdXml.Map map, string key)
        {
            return ((LlsdXml.Array)map.Entries[key]).Items
                .Select(value => ((LlsdXml.Scalar<double>)value).Data)
                .ToArray();
        }

        private static System.Numerics.Quaternion ReadQuaternion(LlsdXml.Map map, string key)
        {
            var values = ReadReals(map, key);
            return new System.Numerics.Quaternion((float)values[0], (float)values[1], (float)values[2], (float)values[3]);
        }

        private sealed class VectorComparer : IEqualityComparer<System.Numerics.Vector3>
        {
            public bool Equals(System.Numerics.Vector3 a, System.Numerics.Vector3 b)
            {
                return System.Numerics.Vector3.Distance(a, b) < 0.0001f;
            }

            public int GetHashCode(System.Numerics.Vector3 value) => value.GetHashCode();
        }

        [Fact]
        public void GenericMessageReaderMatchesTheWriter()
        {
            var experience = Guid.Parse("33333333-2222-3333-4444-555555555555");
            var body = GenericMessageBody("pickinforequest", [experience.ToString("D"), "second"], experience);
            Assert.True(SimMessages.TryReadGenericMessage(body, out var message));
            Assert.Equal("pickinforequest", message.Method);
            Assert.Equal(experience, message.Invoice);
            Assert.Equal(new[] { experience.ToString("D"), "second" }, message.Parameters);
            Assert.False(SimMessages.TryReadGenericMessage(body[..^4], out _));
            Assert.False(SimMessages.TryReadGenericMessage([0], out _));
            Assert.False(SimMessages.TryReadGenericMessage([1, 2, 3], out _));
            Assert.False(SimMessages.TryReadGenericMessage(GenericMessageBody("SomethingElse", ["one"]), out var other) == false);
            Assert.Equal("SomethingElse", other.Method);
        }

        private static byte[] GenericMessageBody(string method, string[] parameters, Guid? invoice = null)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(GridFixture.Agent.ToByteArray(bigEndian: true));
            writer.Write(GridFixture.Session.ToByteArray(bigEndian: true));
            writer.Write(Guid.Empty.ToByteArray(bigEndian: true));
            WriteTerminated(writer, method);
            writer.Write((invoice ?? Guid.Empty).ToByteArray(bigEndian: true));
            writer.Write(checked((byte)parameters.Length));
            foreach (var parameter in parameters)
            {
                WriteTerminated(writer, parameter);
            }

            return stream.ToArray();
        }

        private static void WriteTerminated(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(checked((byte)(bytes.Length + 1)));
            writer.Write(bytes);
            writer.Write((byte)0);
        }
    }
}

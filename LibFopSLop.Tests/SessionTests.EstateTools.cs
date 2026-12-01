using System.Xml.Linq;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task EstateInfoRequestSendsGetInfoAndParsesTheReply()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                using var events = client.Subscribe<EstateInfoReceivedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);

                var requesting = client.Regions.RequestEstateInfoAsync(cancellationToken: token);
                var request = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                Assert.True(SimMessages.TryReadEstateOwnerMessage(request.Body, out var command));
                Assert.Equal("getinfo", command.Method);
                Assert.NotEqual(Guid.Empty, command.Invoice);
                Assert.Equal([string.Empty], command.Parameters);

                var owner = new Guid("11111111-2222-3333-4444-555555555555");
                var covenant = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");
                var parameters = new[]
                {
                    "Fixture Estate", owner.ToString("D"), "7", "17", "3072", "3", covenant.ToString("D"),
                    "1600000000", "1", "abuse@example.invalid",
                };

                // A reply with another invoice is the simulator's unsolicited traffic and must not resolve the request.
                var foreign = SimMessages.EstateOwnerMessage(GridFixture.Agent, GridFixture.Session, "estateupdateinfo",
                    Guid.NewGuid(), parameters);
                grid.Simulator.Send(MessageId.EstateOwnerMessage, 180, foreign, PacketFlags.Reliable);

                var reply = SimMessages.EstateOwnerMessage(GridFixture.Agent, GridFixture.Session, "estateupdateinfo",
                    command.Invoice, parameters);
                grid.Simulator.Send(MessageId.EstateOwnerMessage, 181, reply, PacketFlags.Reliable);

                var info = await requesting;
                Assert.Equal("Fixture Estate", info.Name);
                Assert.Equal(owner, info.OwnerId);
                Assert.Equal(7u, info.EstateId);
                Assert.Equal(17u, info.Flags);
                Assert.Equal(3f, info.SunHour);
                Assert.Equal(3u, info.ParentEstateId);
                Assert.Equal(covenant, info.CovenantId);
                Assert.Equal(1600000000L, info.CovenantTimestamp);
                Assert.True(info.SendToAgentOnly);
                Assert.Equal("abuse@example.invalid", info.AbuseEmail);
                Assert.Equal(info, client.Regions.EstateInfo);
                var observed = await ExpectEventAsync<EstateInfoReceivedEvent>(reader, item => item.Info == info);

                Assert.False(SimMessages.TryReadEstateOwnerMessage(foreign[..^1], out _));
                Assert.False(ClientSession.TryReadEstateInfo(
                    new SimEstateOwnerMessage(GridFixture.Agent, GridFixture.Session, Guid.Empty, "estateupdateinfo",
                        Guid.Empty, ["too", "few"]), out _));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateAndRegionInfoPreferTheirCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            XElement? estatePosted = null;
            XElement? regionPosted = null;
            grid.EstateChangeInfoHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                estatePosted = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            grid.DispatchRegionInfoHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                regionPosted = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);

                // 17 = REGION_FLAGS_SUN_FIXED (1 << 4) plus the low bit; the other estate flags stay false.
                await client.Regions.SetEstateInfoAsync("Fixture Estate", 17, 3f, cancellationToken: token);
                Assert.NotNull(estatePosted);
                var estate = LlsdMap(estatePosted!);
                Assert.Equal("Fixture Estate", estate["estate_name"].Value);
                Assert.Equal("3", estate["sun_hour"].Value);
                Assert.Equal("true", estate["is_sun_fixed"].Value);
                Assert.Equal("false", estate["is_externally_visible"].Value);
                Assert.Equal("false", estate["allow_direct_teleport"].Value);
                Assert.Equal("false", estate["deny_anonymous"].Value);
                Assert.Equal("false", estate["deny_age_unverified"].Value);
                Assert.Equal("false", estate["block_bots"].Value);
                Assert.Equal("false", estate["allow_voice_chat"].Value);
                Assert.Equal("false", estate["override_public_access"].Value);
                Assert.NotEqual(Guid.Empty, Guid.Parse(estate["invoice"].Value));

                await client.Regions.SetRegionInfoAsync(new RegionInfoUpdate(true, false, true, false, 40f, 1.5f,
                    13, true, true)
                {
                    BlockFlyOver = true,
                    BlockParcelSearch = true,
                }, cancellationToken: token);
                Assert.NotNull(regionPosted);
                var region = LlsdMap(regionPosted!);
                Assert.Equal("true", region["block_terraform"].Value);
                Assert.Equal("false", region["block_fly"].Value);
                Assert.Equal("true", region["block_fly_over"].Value);
                Assert.Equal("false", region["allow_land_resell"].Value);
                Assert.Equal("40", region["agent_limit"].Value);
                Assert.Equal("1.5", region["prim_bonus"].Value);
                Assert.Equal("13", region["sim_access"].Value);
                Assert.Equal("true", region["restrict_pushobject"].Value);
                Assert.Equal("true", region["allow_parcel_changes"].Value);
                Assert.Equal("true", region["block_parcel_search"].Value);

                // The capability path does not also send the EstateOwnerMessage form.
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EstateOwnerMessage,
                    TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateAccessReadsTheCapabilityLists()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var allowed = new Guid("11111111-1111-1111-1111-111111111111");
            var banned = new Guid("22222222-2222-2222-2222-222222222222");
            var banning = new Guid("33333333-3333-3333-3333-333333333333");
            var group = new Guid("44444444-4444-4444-4444-444444444444");
            var manager = new Guid("55555555-5555-5555-5555-555555555555");
            grid.EstateAccessHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Task.FromResult(GridFixture.Ok($"""
                    <llsd><map>
                    <key>AllowedAgents</key><array><map><key>id</key><uuid>{allowed:D}</uuid></map></array>
                    <key>AllowedGroups</key><array><map><key>id</key><uuid>{group:D}</uuid></map></array>
                    <key>Managers</key><array><map><key>agent_id</key><uuid>{manager:D}</uuid></map></array>
                    <key>BannedAgents</key><array><map>
                    <key>id</key><uuid>{banned:D}</uuid>
                    <key>last_login_date</key><string>2026-01-02 03:04:05</string>
                    <key>ban_date</key><string>2026-01-03 04:05:06</string>
                    <key>banning_id</key><uuid>{banning:D}</uuid>
                    </map></array>
                    </map></llsd>
                    """));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var lists = await client.Regions.GetEstateAccessAsync(cancellationToken: token);
                Assert.Equal([allowed], lists.AllowedAgents);
                Assert.Equal([group], lists.AllowedGroups);
                Assert.Equal([manager], lists.Managers);
                var row = Assert.Single(lists.BannedAgents);
                Assert.Equal(banned, row.Id);
                Assert.Equal("2026-01-02 03:04:05", row.LastLoginDate);
                Assert.Equal("2026-01-03 04:05:06", row.BanDate);
                Assert.Equal(banning, row.BanningId);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task RegionRestartScheduleReadsAndWritesTheCapabilityBody()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var getCount = 0;
            var posted = new List<XElement>();
            grid.RegionScheduleHandler = async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    getCount++;
                    return GridFixture.Ok(getCount == 1
                        ? "<llsd><map><key>restart</key><map><key>type</key><string>W</string>" +
                          "<key>days</key><string>TR</string><key>time</key><integer>7200</integer></map></map></llsd>"
                        : "<llsd><map/></llsd>");
                }

                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                posted.Add(XElement.Parse(await request.Content.ReadAsStringAsync(ct)));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);

                var weekly = await client.Regions.GetRegionRestartScheduleAsync(cancellationToken: token);
                Assert.NotNull(weekly);
                Assert.False(weekly!.Daily);
                Assert.Equal("TR", weekly.Days);
                Assert.Equal(7200, weekly.TimeSecondsAfterMidnight);
                Assert.Null(await client.Regions.GetRegionRestartScheduleAsync(cancellationToken: token));

                await client.Regions.SetRegionRestartScheduleAsync(
                    new RegionRestartSchedule(false, "tr", 7200), cancellationToken: token);
                var weeklyBody = RestartBody(Assert.Single(posted));
                Assert.Equal("W", weeklyBody["type"].Value);
                Assert.Equal("TR", weeklyBody["days"].Value);
                Assert.Equal("7200", weeklyBody["time"].Value);

                await client.Regions.SetRegionRestartScheduleAsync(
                    new RegionRestartSchedule(true, "SMTWRFA", 3600), cancellationToken: token);
                var dailyBody = RestartBody(posted[1]);
                Assert.Equal("D", dailyBody["type"].Value);
                Assert.Null(dailyBody.GetValueOrDefault("days"));
                Assert.Equal("3600", dailyBody["time"].Value);

                await client.Regions.SetRegionRestartScheduleAsync(
                    new RegionRestartSchedule(false, string.Empty, 0), cancellationToken: token);
                var clearedBody = RestartBody(posted[2]);
                Assert.Equal("W", clearedBody["type"].Value);
                Assert.Equal(string.Empty, clearedBody["days"].Value);

                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Regions.SetRegionRestartScheduleAsync(
                        new RegionRestartSchedule(false, "TX", 0), cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Regions.SetRegionRestartScheduleAsync(
                        new RegionRestartSchedule(true, string.Empty, 86400), cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SimConsoleAsyncPrefersTheAsyncCapabilityAndPublishesEqReplies()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            XElement? posted = null;
            grid.SimConsoleAsyncHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("application/llsd+xml", request.Content!.Headers.ContentType?.MediaType);
                posted = XElement.Parse(await request.Content.ReadAsStringAsync(ct));
                return GridFixture.Ok("<llsd><map/></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                using var replies = client.Subscribe<SimConsoleResponseEvent>();
                await using var reader = replies.ReadAllAsync(token).GetAsyncEnumerator(token);

                var result = await client.Regions.RunConsoleCommandAsync("help", cancellationToken: token);
                Assert.True(result.Asynchronous);
                Assert.Null(result.Text);
                Assert.NotNull(posted);
                Assert.Equal("llsd", posted!.Name.LocalName);
                Assert.Equal("help", posted.Element("string")!.Value);

                var poll = await grid.Polls.Reader.ReadAsync(token);
                poll.Batch.SetResult(Batch(1, """
                    <map><key>message</key><string>SimConsoleResponse</string><key>body</key><map>
                    <key>body</key><string>Help text</string></map></map>
                    """));
                var reply = await ExpectEventAsync<SimConsoleResponseEvent>(reader, item => item.Body == "Help text");
                Assert.Equal("Help text", reply.Body);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SimConsoleFallsBackToTheLegacyCapabilityBody()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.SimConsoleHandler = async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var posted = XElement.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(("llsd", "help"), (posted.Name.LocalName, posted.Element("string")!.Value));
                return GridFixture.Ok("<llsd><string>legacy reply</string></llsd>");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var result = await client.Regions.RunConsoleCommandAsync("help", cancellationToken: token);
                Assert.False(result.Asynchronous);
                Assert.Equal("legacy reply", result.Text);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static Dictionary<string, XElement> RestartBody(XElement document)
        {
            var restart = document.Element("map")!.Elements("key").Single(key => key.Value == "restart")
                .ElementsAfterSelf().First();
            Assert.Equal("map", restart.Name.LocalName);
            return restart.Elements("key").ToDictionary(key => key.Value, key => key.ElementsAfterSelf().First());
        }

        private static Dictionary<string, XElement> LlsdMap(XElement document)
        {
            return document.Element("map")!.Elements("key")
                .ToDictionary(key => key.Value, key => key.ElementsAfterSelf().First());
        }

        [Fact]
        public async Task EstateToolCommandsSendTheViewerParameters()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var target = new Guid("22222222-3333-4444-5555-666666666666");
                var experience = new Guid("33333333-4444-5555-6666-777777777777");
                var covenant = new Guid("44444444-5555-6666-7777-888888888888");
                var texture = new Guid("55555555-6666-7777-8888-999999999999");
                var otherTexture = new Guid("66666666-7777-8888-9999-aaaaaaaaaaaa");

                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetEstateInfoAsync("Fixture Estate", 17, 3f, cancellationToken: token),
                    "estatechangeinfo", "Fixture Estate", "17", "3072");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetRegionInfoAsync(new RegionInfoUpdate(true, false, true, false, 40f, 1.5f,
                        13, true, true), cancellationToken: token),
                    "setregioninfo", "Y", "N", "Y", "N", "40.000000", "1.500000", "13", "Y", "Y");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetRegionDebugAsync(true, false, true, cancellationToken: token),
                    "setregiondebug", "Y", "N", "Y");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.RestartRegionAsync(120, cancellationToken: token),
                    "restart", "120");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.RestartRegionAsync(-1, cancellationToken: token),
                    "restart", "-1");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.KickFromEstateAsync(target, cancellationToken: token),
                    "kickestate", target.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.TeleportHomeUserAsync(target, cancellationToken: token),
                    "teleporthomeuser", GridFixture.Agent.ToString("D"), target.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.TeleportHomeAllUsersAsync(cancellationToken: token),
                    "teleporthomeallusers", GridFixture.Agent.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SendSimulatorMessageAsync("Region message", "Fixture Bot",
                        cancellationToken: token),
                    "simulatormessage", "-1", "-1", GridFixture.Agent.ToString("D"), "Fixture Bot", "Region message");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SendEstateMessageAsync("Estate message", "Fixture Bot",
                        cancellationToken: token),
                    "instantmessage", "Fixture Bot", "Estate message");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetEstateAccessAsync(EstateAccessChange.AllowedAgentAdd, target,
                        cancellationToken: token),
                    "estateaccessdelta", GridFixture.Agent.ToString("D"), "4", target.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetEstateExperienceAsync(EstateExperienceChange.AllowedAdd, experience,
                        cancellationToken: token),
                    "estateexperiencedelta", GridFixture.Agent.ToString("D"), "16", experience.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SetEstateCovenantAsync(covenant, cancellationToken: token),
                    "estatechangecovenantid", covenant.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.ReturnEstateObjectsAsync(
                        EstateObjectReturnFlags.AlwaysReturnObjects | EstateObjectReturnFlags.ScriptedOnly, target,
                        cancellationToken: token),
                    "estateobjectreturn", "6", target.ToString("D"));
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.RequestTopCollidersAsync(cancellationToken: token),
                    "colliders", "1");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.RequestTopScriptsAsync(cancellationToken: token),
                    "scripts", "6");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.BakeTerrainAsync(cancellationToken: token),
                    "terrain", "bake");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SendTerrainTextureDetailAsync([(0, texture), (1, otherTexture)],
                        cancellationToken: token),
                    "texturedetail", $"0 {texture:D}", $"1 {otherTexture:D}");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.SendTerrainTextureHeightsAsync([(0, 1.5f, 2.25f)], cancellationToken: token),
                    "textureheights", "0 1.500000 2.250000");
                await AssertEstateCommandAsync(grid, token,
                    () => client.Regions.CommitTerrainTexturesAsync(cancellationToken: token),
                    "texturecommit", string.Empty);

                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Regions.KickFromEstateAsync(Guid.Empty, cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    client.Regions.SetRegionInfoAsync(new RegionInfoUpdate(false, false, false, false,
                        float.NaN, 1f, 13, false, false), cancellationToken: token));
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    client.Regions.SendSimulatorMessageAsync("", "Fixture Bot", cancellationToken: token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateMessagesResolveTheSenderNameThroughUuidNameRequest()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token, estateManager: true, simOwner: GridFixture.Session);
                var sending = client.Regions.SendSimulatorMessageAsync("Resolved name", cancellationToken: token);
                var nameRequest = await grid.Simulator.ExpectAsync(MessageId.UUIDNameRequest, token);
                Assert.Equal(GridFixture.Agent, new Guid(nameRequest.Body.AsSpan(1, 16), bigEndian: true));
                grid.Simulator.Send(MessageId.UUIDNameReply, 190,
                    NameReplyBody([(GridFixture.Agent, "Fixture", "Bot")]), PacketFlags.Reliable);

                var command = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
                Assert.True(SimMessages.TryReadEstateOwnerMessage(command.Body, out var message));
                Assert.Equal("simulatormessage", message.Method);
                Assert.Equal("Fixture Bot", message.Parameters[3]);
                await sending;
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task EstateToolsRequireEstateRights()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var denied = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.RequestEstateInfoAsync(cancellationToken: token));
                Assert.Equal("EstatePermissionRequired", denied.Code);
                var deniedRestart = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.RestartRegionAsync(120, cancellationToken: token));
                Assert.Equal("EstatePermissionRequired", deniedRestart.Code);
                var deniedAccess = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.GetEstateAccessAsync(cancellationToken: token));
                Assert.Equal("EstatePermissionRequired", deniedAccess.Code);
                var deniedSchedule = await Assert.ThrowsAsync<EstateException>(() =>
                    client.Regions.GetRegionRestartScheduleAsync(cancellationToken: token));
                Assert.Equal("EstatePermissionRequired", deniedSchedule.Code);
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.EstateOwnerMessage,
                    TimeSpan.FromMilliseconds(200), token));
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task AssertEstateCommandAsync(NameGrid grid, CancellationToken token, Func<Task> send,
            string method, params string[] parameters)
        {
            await send();
            var packet = await grid.Simulator.ExpectAsync(MessageId.EstateOwnerMessage, token);
            Assert.True(SimMessages.TryReadEstateOwnerMessage(packet.Body, out var command));
            Assert.Equal(method, command.Method);
            Assert.Equal(parameters, command.Parameters);
        }
    }
}

using System.Globalization;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>The estate as published by the EstateOwnerMessage "estateupdateinfo" reply (llestateinfomodel.cpp:94-110).</summary>
    public sealed record EstateInfo(string Name, Guid OwnerId, uint EstateId, uint Flags, float SunHour,
        uint ParentEstateId, Guid CovenantId, long CovenantTimestamp, bool SendToAgentOnly, string AbuseEmail);

    /// <summary>The region settings the viewer's General tab sends with EstateOwnerMessage "setregioninfo".</summary>
    public sealed record RegionInfoUpdate(bool BlockTerraform, bool BlockFly, bool AllowDamage, bool AllowLandResale,
        float AgentLimit, float ObjectBonus, int SimAccess, bool RestrictPushObject, bool AllowParcelChanges)
    {
        /// <summary>Only sent by the DispatchRegionInfo capability path; the UDP setregioninfo body omits it.</summary>
        public bool BlockFlyOver { get; init; }

        /// <summary>Only sent by the DispatchRegionInfo capability path; the UDP setregioninfo body omits it.</summary>
        public bool BlockParcelSearch { get; init; }
    }

    /// <summary>ESTATE_ACCESS_* operation flags for "estateaccessdelta" (llregionflags.h:169-181).</summary>
    [Flags]
    public enum EstateAccessChange : uint
    {
        None = 0,
        ApplyToAllEstates = 1u << 0,
        ApplyToManagedEstates = 1u << 1,
        AllowedAgentAdd = 1u << 2,
        AllowedAgentRemove = 1u << 3,
        AllowedGroupAdd = 1u << 4,
        AllowedGroupRemove = 1u << 5,
        BannedAgentAdd = 1u << 6,
        BannedAgentRemove = 1u << 7,
        ManagerAdd = 1u << 8,
        ManagerRemove = 1u << 9,
        NoReply = 1u << 10,
    }

    /// <summary>ESTATE_EXPERIENCE_* operation flags for "estateexperiencedelta" (llregionflags.h:203-208).</summary>
    [Flags]
    public enum EstateExperienceChange : uint
    {
        None = 0,
        ApplyToAllEstates = 1u << 0,
        ApplyToManagedEstates = 1u << 1,
        TrustedAdd = 1u << 2,
        TrustedRemove = 1u << 3,
        AllowedAdd = 1u << 4,
        AllowedRemove = 1u << 5,
        BlockedAdd = 1u << 6,
        BlockedRemove = 1u << 7,
        NoReply = 1u << 10,
    }

    /// <summary>SWD_* flags for the estate-wide "estateobjectreturn" command (llregionflags.h:188-191).</summary>
    [Flags]
    public enum EstateObjectReturnFlags : uint
    {
        None = 0,
        OthersLandOnly = 1u << 0,
        AlwaysReturnObjects = 1u << 1,
        ScriptedOnly = 1u << 2,
    }

    /// <summary>One banned resident from the EstateAccess capability, including the ban metadata the viewer shows.</summary>
    public sealed record EstateBannedAgent(Guid Id, string LastLoginDate, string BanDate, Guid BanningId);

    /// <summary>The estate's allowed/banned residents, allowed groups and managers (EstateAccess capability).</summary>
    public sealed record EstateAccessLists(IReadOnlyList<Guid> AllowedAgents,
        IReadOnlyList<EstateBannedAgent> BannedAgents, IReadOnlyList<Guid> AllowedGroups,
        IReadOnlyList<Guid> Managers);

    /// <summary>
    /// A region restart schedule from the RegionSchedule capability. Daily schedules have no day mask; weekly
    /// schedules use the uppercase SMTWRFA day letters. Time is seconds after UTC midnight.
    /// </summary>
    public sealed record RegionRestartSchedule(bool Daily, string Days, int TimeSecondsAfterMidnight);

    /// <summary>The result of a simulator console command: asynchronous replies arrive as SimConsoleResponseEvent.</summary>
    public sealed record SimConsoleResult(bool Asynchronous, string? Text);

    /// <summary>Published when the EventQueueGet SimConsoleResponse event carries a console reply body.</summary>
    public sealed record SimConsoleResponseEvent(string Body) : ClientEvent;

    /// <summary>Published when an "estateupdateinfo" reply is parsed into an estate record.</summary>
    public sealed record EstateInfoReceivedEvent(EstateInfo Info) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private EstateInfo? _estateInfo;

        internal EstateInfo? EstateInfo => _estateInfo;

        /// <summary>
        /// Requests the estate record with EstateOwnerMessage "getinfo" and parses the matching
        /// "estateupdateinfo" reply (llfloaterregioninfo.cpp:2405-2420; llestateinfomodel.cpp:94-110).
        /// </summary>
        internal async Task<EstateInfo> RequestEstateInfoAsync(ulong regionHandle, CancellationToken token)
        {
            using var replies = _events.Subscribe<EstateOwnerMessageReceivedEvent>(8);
            var invoice = Guid.NewGuid();
            var targetRegion = regionHandle == 0 ? _login!.RegionHandle : regionHandle;
            await SendEstateCommandAsync(regionHandle, "getinfo", invoice, [], token).ConfigureAwait(false);
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                await foreach (var reply in replies.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    if (reply.RegionHandle == targetRegion
                        && reply.Message.Invoice == invoice
                        && string.Equals(reply.Message.Method, "estateupdateinfo", StringComparison.Ordinal) == true
                        && TryReadEstateInfo(reply.Message, out var info) == true)
                    {
                        return info;
                    }
                }

                throw new EstateException("EstateInfoTimeout");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new EstateException("EstateInfoTimeout");
            }
        }

        // llregionflags.h estate flag bits used by the EstateChangeInfo capability body.
        private const ulong RegionFlagSunFixed = 1UL << 4;
        private const ulong RegionFlagAllowAccessOverride = 1UL << 5;
        private const ulong RegionFlagExternallyVisible = 1UL << 15;
        private const ulong RegionFlagAllowDirectTeleport = 1UL << 20;
        private const ulong RegionFlagDenyAnonymous = 1UL << 23;
        private const ulong RegionFlagAllowVoice = 1UL << 28;
        private const ulong RegionFlagDenyAgeUnverified = 1UL << 30;
        private const ulong RegionFlagDenyBots = 1UL << 31;

        /// <summary>
        /// LLEstateInfoModel::sendEstateInfo (llestateinfomodel.cpp:146-222): posts the estate document to the
        /// EstateChangeInfo capability when granted, otherwise sends the dataserver fallback with the estate name,
        /// decimal flags and the fixed-sun hour scaled by 1024.
        /// </summary>
        internal async Task SetEstateInfoAsync(ulong regionHandle, string name, uint flags, float sunHour,
            CancellationToken token)
        {
            if (name is null)
            {
                throw new ArgumentNullException(nameof(name));
            }

            if (_capabilities?.Contains("EstateChangeInfo") == true)
            {
                LlsdXml.Value Value(ulong bit)
                {
                    return new LlsdXml.Scalar<bool>((flags & bit) != 0);
                }

                var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["estate_name"] = new LlsdXml.Scalar<string>(name),
                    ["sun_hour"] = new LlsdXml.Scalar<double>(sunHour),
                    ["is_sun_fixed"] = Value(RegionFlagSunFixed),
                    ["is_externally_visible"] = Value(RegionFlagExternallyVisible),
                    ["allow_direct_teleport"] = Value(RegionFlagAllowDirectTeleport),
                    ["deny_anonymous"] = Value(RegionFlagDenyAnonymous),
                    ["deny_age_unverified"] = Value(RegionFlagDenyAgeUnverified),
                    ["block_bots"] = Value(RegionFlagDenyBots),
                    ["allow_voice_chat"] = Value(RegionFlagAllowVoice),
                    ["override_public_access"] = Value(RegionFlagAllowAccessOverride),
                    ["invoice"] = new LlsdXml.Scalar<Guid>(Guid.NewGuid()),
                };
                var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
                var response = await SendCapabilityAsync("EstateChangeInfo", HttpMethod.Post, token, bytes,
                    LlsdXml.MediaType, null).ConfigureAwait(false);
                if (response.Status is < 200 or >= 300)
                {
                    throw new EstateException("EstateInfoRejected");
                }

                return;
            }

            var parameters = new[]
            {
                name,
                flags.ToString(CultureInfo.InvariantCulture),
                ((int)(sunHour * 1024f)).ToString(CultureInfo.InvariantCulture),
            };
            await SendEstateCommandAsync(regionHandle, "estatechangeinfo", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// LLPanelRegionGeneralInfo::sendUpdate (llfloaterregioninfo.cpp:1170-1245): posts the ten-field region
        /// document to the DispatchRegionInfo capability when granted, otherwise sends EstateOwnerMessage
        /// "setregioninfo" with the viewer's nine-parameter body.
        /// </summary>
        internal async Task SetRegionInfoAsync(ulong regionHandle, RegionInfoUpdate update, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(update);
            if (float.IsFinite(update.AgentLimit) == false || float.IsFinite(update.ObjectBonus) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(update), "The agent limit and object bonus must be finite.");
            }

            if (_capabilities?.Contains("DispatchRegionInfo") == true)
            {
                var fields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["block_terraform"] = new LlsdXml.Scalar<bool>(update.BlockTerraform),
                    ["block_fly"] = new LlsdXml.Scalar<bool>(update.BlockFly),
                    ["block_fly_over"] = new LlsdXml.Scalar<bool>(update.BlockFlyOver),
                    ["allow_land_resell"] = new LlsdXml.Scalar<bool>(update.AllowLandResale),
                    ["agent_limit"] = new LlsdXml.Scalar<double>(update.AgentLimit),
                    ["prim_bonus"] = new LlsdXml.Scalar<double>(update.ObjectBonus),
                    ["sim_access"] = new LlsdXml.Scalar<int>(update.SimAccess),
                    ["restrict_pushobject"] = new LlsdXml.Scalar<bool>(update.RestrictPushObject),
                    ["allow_parcel_changes"] = new LlsdXml.Scalar<bool>(update.AllowParcelChanges),
                    ["block_parcel_search"] = new LlsdXml.Scalar<bool>(update.BlockParcelSearch),
                };
                var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
                var response = await SendCapabilityAsync("DispatchRegionInfo", HttpMethod.Post, token, bytes,
                    LlsdXml.MediaType, null).ConfigureAwait(false);
                if (response.Status is < 200 or >= 300)
                {
                    throw new EstateException("RegionInfoRejected");
                }

                return;
            }

            // llfloaterregioninfo.cpp:1170-1240: Y/N flags, two %f values, then the access code and two more Y/N flags.
            var parameters = new[]
            {
                YesNo(update.BlockTerraform),
                YesNo(update.BlockFly),
                YesNo(update.AllowDamage),
                YesNo(update.AllowLandResale),
                update.AgentLimit.ToString("F6", CultureInfo.InvariantCulture),
                update.ObjectBonus.ToString("F6", CultureInfo.InvariantCulture),
                update.SimAccess.ToString(CultureInfo.InvariantCulture),
                YesNo(update.RestrictPushObject),
                YesNo(update.AllowParcelChanges),
            };
            await SendEstateCommandAsync(regionHandle, "setregioninfo", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        internal Task SetRegionDebugAsync(ulong regionHandle, bool disableScripts, bool disableCollisions,
            bool disablePhysics, CancellationToken token)
        {
            var parameters = new[]
            {
                YesNo(disableScripts),
                YesNo(disableCollisions),
                YesNo(disablePhysics),
            };
            return SendEstateCommandAsync(regionHandle, "setregiondebug", Guid.NewGuid(), parameters, token);
        }

        internal Task RestartRegionAsync(ulong regionHandle, int delaySeconds, CancellationToken token)
        {
            var parameters = new[] { delaySeconds.ToString(CultureInfo.InvariantCulture) };
            return SendEstateCommandAsync(regionHandle, "restart", Guid.NewGuid(), parameters, token);
        }

        internal Task KickFromEstateAsync(ulong regionHandle, Guid agentId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            var parameters = new[] { agentId.ToString("D") };
            return SendEstateCommandAsync(regionHandle, "kickestate", Guid.NewGuid(), parameters, token);
        }

        internal async Task TeleportHomeUserAsync(ulong regionHandle, Guid agentId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(agentId, Guid.Empty);
            var login = _login ?? throw new InvalidOperationException("Teleporting a resident home requires a ready session.");
            var parameters = new[] { login.Agent.ToString("D"), agentId.ToString("D") };
            await SendEstateCommandAsync(regionHandle, "teleporthomeuser", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        internal async Task TeleportHomeAllUsersAsync(ulong regionHandle, CancellationToken token)
        {
            var login = _login ?? throw new InvalidOperationException("Teleporting residents home requires a ready session.");
            await SendEstateCommandAsync(regionHandle, "teleporthomeallusers", Guid.NewGuid(),
                [login.Agent.ToString("D")], token).ConfigureAwait(false);
        }

        internal async Task SendSimulatorMessageAsync(ulong regionHandle, string text, string? senderName,
            CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            var login = _login ?? throw new InvalidOperationException("Messaging the region requires a ready session.");
            var name = await ResolveOwnNameAsync(senderName, token).ConfigureAwait(false);
            var parameters = new[]
            {
                "-1",
                "-1",
                login.Agent.ToString("D"),
                name,
                text,
            };
            await SendEstateCommandAsync(regionHandle, "simulatormessage", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        internal async Task SendEstateMessageAsync(ulong regionHandle, string text, string? senderName,
            CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            var name = await ResolveOwnNameAsync(senderName, token).ConfigureAwait(false);
            await SendEstateCommandAsync(regionHandle, "instantmessage", Guid.NewGuid(), [name, text], token)
                .ConfigureAwait(false);
        }

        internal async Task SetEstateAccessAsync(ulong regionHandle, EstateAccessChange change, Guid targetId,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(targetId, Guid.Empty);
            var login = _login ?? throw new InvalidOperationException("Changing estate access requires a ready session.");
            var parameters = new[]
            {
                login.Agent.ToString("D"),
                ((uint)change).ToString(CultureInfo.InvariantCulture),
                targetId.ToString("D"),
            };
            await SendEstateCommandAsync(regionHandle, "estateaccessdelta", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        internal async Task SetEstateExperienceAsync(ulong regionHandle, EstateExperienceChange change, Guid experienceId,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(experienceId, Guid.Empty);
            var login = _login ?? throw new InvalidOperationException("Changing estate experiences requires a ready session.");
            var parameters = new[]
            {
                login.Agent.ToString("D"),
                ((uint)change).ToString(CultureInfo.InvariantCulture),
                experienceId.ToString("D"),
            };
            await SendEstateCommandAsync(regionHandle, "estateexperiencedelta", Guid.NewGuid(), parameters, token)
                .ConfigureAwait(false);
        }

        internal Task SetEstateCovenantAsync(ulong regionHandle, Guid covenantId, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "estatechangecovenantid", Guid.NewGuid(),
                [covenantId.ToString("D")], token);
        }

        internal Task ReturnEstateObjectsAsync(ulong regionHandle, EstateObjectReturnFlags flags, Guid ownerId,
            CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(ownerId, Guid.Empty);
            var parameters = new[]
            {
                ((uint)flags).ToString(CultureInfo.InvariantCulture),
                ownerId.ToString("D"),
            };
            return SendEstateCommandAsync(regionHandle, "estateobjectreturn", Guid.NewGuid(), parameters, token);
        }

        internal Task RequestTopCollidersAsync(ulong regionHandle, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "colliders", Guid.NewGuid(), ["1"], token);
        }

        internal Task RequestTopScriptsAsync(ulong regionHandle, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "scripts", Guid.NewGuid(), ["6"], token);
        }

        internal Task BakeTerrainAsync(ulong regionHandle, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "terrain", Guid.NewGuid(), ["bake"], token);
        }

        internal Task SendTerrainTextureDetailAsync(ulong regionHandle, IReadOnlyList<(int Index, Guid AssetId)> textures,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(textures);
            var parameters = textures
                .Select(texture => $"{texture.Index.ToString(CultureInfo.InvariantCulture)} {texture.AssetId:D}")
                .ToArray();
            return SendEstateCommandAsync(regionHandle, "texturedetail", Guid.NewGuid(), parameters, token);
        }

        internal Task SendTerrainTextureHeightsAsync(ulong regionHandle,
            IReadOnlyList<(int Corner, float Start, float Range)> heights, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(heights);
            var parameters = heights
                .Select(height => string.Join(" ",
                    height.Corner.ToString(CultureInfo.InvariantCulture),
                    height.Start.ToString("F6", CultureInfo.InvariantCulture),
                    height.Range.ToString("F6", CultureInfo.InvariantCulture)))
                .ToArray();
            return SendEstateCommandAsync(regionHandle, "textureheights", Guid.NewGuid(), parameters, token);
        }

        internal Task CommitTerrainTexturesAsync(ulong regionHandle, CancellationToken token)
        {
            return SendEstateCommandAsync(regionHandle, "texturecommit", Guid.NewGuid(), [], token);
        }

        /// <summary>
        /// GETs the estate access lists (llfloaterregioninfo.cpp:4120-4245): AllowedAgents, BannedAgents (with
        /// last_login_date, ban_date and banning_id), AllowedGroups and Managers (agent_id).
        /// </summary>
        internal async Task<EstateAccessLists> GetEstateAccessAsync(ulong regionHandle, CancellationToken token)
        {
            RequireEstatePermission(regionHandle);
            var reply = await SendCapabilityAsync("EstateAccess", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw new EstateException("EstateAccessResponseInvalid");
            }

            return new EstateAccessLists(
                ReadEstateIdArray(map, "AllowedAgents", "id"),
                ReadEstateBannedAgents(map),
                ReadEstateIdArray(map, "AllowedGroups", "id"),
                ReadEstateIdArray(map, "Managers", "agent_id"));
        }

        private static IReadOnlyList<Guid> ReadEstateIdArray(LlsdXml.Map map, string key, string idKey)
        {
            if (map.Entries.GetValueOrDefault(key) is not LlsdXml.Array rows)
            {
                return Array.Empty<Guid>();
            }

            var ids = new List<Guid>(rows.Items.Count);
            foreach (var row in rows.Items)
            {
                if (row is not LlsdXml.Map entry)
                {
                    continue;
                }

                var id = ReadUuid(entry, idKey);
                if (id != Guid.Empty)
                {
                    ids.Add(id);
                }
            }

            return ids.AsReadOnly();
        }

        private static IReadOnlyList<EstateBannedAgent> ReadEstateBannedAgents(LlsdXml.Map map)
        {
            if (map.Entries.GetValueOrDefault("BannedAgents") is not LlsdXml.Array rows)
            {
                return Array.Empty<EstateBannedAgent>();
            }

            var banned = new List<EstateBannedAgent>(rows.Items.Count);
            foreach (var row in rows.Items)
            {
                if (row is not LlsdXml.Map entry)
                {
                    continue;
                }

                var id = ReadUuid(entry, "id");
                if (id == Guid.Empty)
                {
                    continue;
                }

                banned.Add(new EstateBannedAgent(id, ReadScalarString(entry, "last_login_date"),
                    ReadScalarString(entry, "ban_date"), ReadUuid(entry, "banning_id")));
            }

            return banned.AsReadOnly();
        }

        /// <summary>
        /// GETs the region restart schedule (llfloaterregionrestartschedule.cpp:264-365). A response without a
        /// "restart" map means no schedule is set; type "W" is weekly with an SMTWRFA day mask, anything else is daily.
        /// </summary>
        internal async Task<RegionRestartSchedule?> GetRegionRestartScheduleAsync(ulong regionHandle,
            CancellationToken token)
        {
            RequireEstatePermission(regionHandle);
            var reply = await SendCapabilityAsync("RegionSchedule", HttpMethod.Get, token, null, null, null)
                .ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw new EstateException("RegionScheduleResponseInvalid");
            }

            if (map.Entries.GetValueOrDefault("restart") is not LlsdXml.Map restart)
            {
                return null;
            }

            var type = ReadScalarString(restart, "type");
            var days = ReadScalarString(restart, "days").ToUpperInvariant();
            var time = restart.Entries.GetValueOrDefault("time") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<string> text when int.TryParse(text.Data, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var parsed) == true => parsed,
                _ => 0,
            };
            return new RegionRestartSchedule(string.Equals(type, "W", StringComparison.Ordinal) == false, days, time);
        }

        /// <summary>
        /// POSTs the RegionSchedule document (llfloaterregionrestartschedule.cpp:143-198). All seven days are sent as
        /// type "D" without a mask; fewer days use type "W" with the uppercase SMTWRFA letters; an empty mask clears
        /// the schedule. Time is seconds after UTC midnight.
        /// </summary>
        internal async Task SetRegionRestartScheduleAsync(ulong regionHandle, RegionRestartSchedule schedule,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(schedule);
            if (schedule.TimeSecondsAfterMidnight is < 0 or >= 24 * 60 * 60)
            {
                throw new ArgumentOutOfRangeException(nameof(schedule), schedule.TimeSecondsAfterMidnight,
                    "The restart time must be within one day.");
            }

            var days = (schedule.Days ?? string.Empty).ToUpperInvariant();
            if (schedule.Daily == false)
            {
                if (days.Any(day => "SMTWRFA".Contains(day, StringComparison.Ordinal) == false))
                {
                    throw new ArgumentException("Days must use the SMTWRFA letters.", nameof(schedule));
                }

                if (days.Distinct().Count() != days.Length)
                {
                    throw new ArgumentException("Days cannot repeat a letter.", nameof(schedule));
                }
            }

            RequireEstatePermission(regionHandle);
            // The viewer only keeps "W" when fewer than seven days are checked; a full week is type "D" with no mask.
            var daily = schedule.Daily || days.Length == 7;
            var restartFields = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["type"] = new LlsdXml.Scalar<string>(daily ? "D" : "W"),
                ["time"] = new LlsdXml.Scalar<int>(schedule.TimeSecondsAfterMidnight),
            };
            if (daily == false)
            {
                restartFields["days"] = new LlsdXml.Scalar<string>(days);
            }

            var body = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["restart"] = new LlsdXml.Map(restartFields),
            });
            var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(body));
            var response = await SendCapabilityAsync("RegionSchedule", HttpMethod.Post, token, bytes,
                LlsdXml.MediaType, null).ConfigureAwait(false);
            if (response.Status is < 200 or >= 300)
            {
                throw new EstateException("RegionScheduleRejected");
            }
        }

        /// <summary>
        /// Posts a region debug-console command (llfloaterregiondebugconsole.cpp:136-166): SimConsoleAsync when granted
        /// (the reply arrives over EventQueueGet as SimConsoleResponse), otherwise the legacy SimConsole capability
        /// whose body is the reply text.
        /// </summary>
        internal async Task<SimConsoleResult> RunConsoleCommandAsync(ulong regionHandle, string command,
            CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(command);
            RequireEstatePermission(regionHandle);
            var bytes = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Scalar<string>(command)));
            if (_capabilities?.Contains("SimConsoleAsync") == true)
            {
                await SendCapabilityAsync("SimConsoleAsync", HttpMethod.Post, token, bytes, LlsdXml.MediaType, null)
                    .ConfigureAwait(false);
                return new SimConsoleResult(true, null);
            }

            if (_capabilities?.Contains("SimConsole") == true)
            {
                var reply = await SendCapabilityAsync("SimConsole", HttpMethod.Post, token, bytes, LlsdXml.MediaType,
                    null).ConfigureAwait(false);
                return new SimConsoleResult(false, ReadConsoleReply(reply));
            }

            throw new EstateException("SimConsoleNotGranted");
        }

        private static string ReadConsoleReply(CapabilityResponse response)
        {
            try
            {
                if (response.ReadLlsdXml() is LlsdXml.Scalar<string> text)
                {
                    return text.Data;
                }
            }
            catch (LlsdXml.ParseException)
            {
            }

            return response.ReadText();
        }

        private async Task<string> ResolveOwnNameAsync(string? senderName, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(senderName) == false)
            {
                return senderName;
            }

            var login = _login ?? throw new InvalidOperationException("Resolving the agent name requires a ready session.");
            if (FindAgentName(login.Agent) is { } cached)
            {
                return cached.FullName;
            }

            var names = await ResolveAgentNamesAsync([login.Agent], token).ConfigureAwait(false);
            return names[0].FullName;
        }

        private static string YesNo(bool value)
        {
            return value ? "Y" : "N";
        }

        /// <summary>
        /// LLDispatchEstateUpdateInfo and LLEstateInfoModel::update (llfloaterregioninfo.cpp:2993-3020;
        /// llestateinfomodel.cpp:94-110): name, owner id, estate id, flags, fixed-sun hour * 1024, then parent estate,
        /// covenant id/timestamp, send-to-agent-only and abuse e-mail.
        /// </summary>
        internal static bool TryReadEstateInfo(SimEstateOwnerMessage message, out EstateInfo info)
        {
            info = null!;
            if (string.Equals(message.Method, "estateupdateinfo", StringComparison.Ordinal) == false
                || message.Parameters.Count < 5)
            {
                return false;
            }

            var parameters = message.Parameters;
            if (Guid.TryParse(parameters[1], out var ownerId) == false
                || uint.TryParse(parameters[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var estateId) == false
                || uint.TryParse(parameters[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) == false
                || float.TryParse(parameters[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var sunHourScaled) == false)
            {
                return false;
            }

            var parentEstateId = 0u;
            if (parameters.Count > 5)
            {
                _ = uint.TryParse(parameters[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out parentEstateId);
            }

            var covenantId = Guid.Empty;
            if (parameters.Count > 6)
            {
                _ = Guid.TryParse(parameters[6], out covenantId);
            }

            var covenantTimestamp = 0L;
            if (parameters.Count > 7)
            {
                _ = long.TryParse(parameters[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out covenantTimestamp);
            }

            var sendToAgentOnly = false;
            if (parameters.Count > 8)
            {
                sendToAgentOnly = string.Equals(parameters[8], "true", StringComparison.OrdinalIgnoreCase) == true
                    || string.Equals(parameters[8], "1", StringComparison.Ordinal) == true;
            }

            var abuseEmail = parameters.Count > 9 ? parameters[9] : string.Empty;
            info = new EstateInfo(parameters[0], ownerId, estateId, flags, sunHourScaled / 1024f, parentEstateId,
                covenantId, covenantTimestamp, sendToAgentOnly, abuseEmail);
            return true;
        }
    }
}

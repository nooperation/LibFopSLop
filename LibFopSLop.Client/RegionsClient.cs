namespace LibFopSLop.Client
{
    /// <summary>The region the agent is currently in.</summary>
    public sealed record CurrentRegion(ulong Handle, string Name, ulong Flags)
    {
        /// <summary>The simulator region UUID from RegionHandshake RegionInfo2, or empty when the simulator omits it.</summary>
        public Guid RegionId { get; init; }

        /// <summary>Object capacity last supplied by SimStats, or zero before the first sample.</summary>
        public uint ObjectCapacity { get; init; }

        /// <summary>Region access code from the handshake or latest RegionInfo.</summary>
        public byte SimAccess { get; init; }

        /// <summary>Water height from the handshake or latest RegionInfo.</summary>
        public float WaterHeight { get; init; }

        /// <summary>Billable factor from the handshake or latest RegionInfo.</summary>
        public float BillableFactor { get; init; }
    }

    /// <summary>Region-level state: the active region, its neighbours, and the values the simulator publishes.</summary>
    public sealed class RegionsClient
    {
        private readonly SecondLifeClient _client;

        internal RegionsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Computes the handle of the region containing a grid-global X/Y, matching the viewer's
        /// <c>to_region_handle</c> (llregionhandle.h:40-64). Use it to derive <see cref="ObjectCreation.RegionHandle"/>
        /// from a global create-ray endpoint.
        /// </summary>
        public static ulong HandleFromGlobal(double globalX, double globalY)
        {
            if (globalX < 0 || globalY < 0 || double.IsFinite(globalX) == false || double.IsFinite(globalY) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(globalX), "Grid-global coordinates must be finite and non-negative.");
            }

            var x = (uint)globalX;
            x -= x % 256u;
            var y = (uint)globalY;
            y -= y % 256u;
            return ((ulong)x << 32) | y;
        }
        /// <summary>The active region, or null before region entry.</summary>
        public CurrentRegion? Current => _client.GetConnectedSession().CurrentRegion;

        /// <summary>Announced neighbour regions by handle; each one has its own circuit and handshake.</summary>
        public IReadOnlyList<ulong> Neighbors => _client.GetConnectedSession().NeighborRegions;

        /// <summary>
        /// Whether a request that needs the region's capabilities can be sent now: false between a crossing and the
        /// destination's entry, for a child region whose seed has not answered, and for an unknown region. A periodic
        /// request can skip its turn on false instead of failing. Zero is the agent's region.
        /// </summary>
        public bool HasCapabilities(ulong regionHandle = 0)
        {
            return _client.GetActiveSessionOrNull()?.HasRegionCapabilities(regionHandle) ?? false;
        }

        /// <summary>
        /// The SimulatorFeatures document for one connected region (the active region or a seeded child
        /// region), or null before that region reports it. Each simulator advertises its own feature set;
        /// child regions are fetched from their EstablishAgentCommunication seed.
        /// </summary>
        public Protocol.Http.SimulatorFeatures? GetSimulatorFeatures(ulong regionHandle)
        {
            return _client.GetConnectedSession().GetSimulatorFeaturesForRegion(regionHandle);
        }

        /// <summary>
        /// The RegionHandshake for one connected region: the active region or a child that answered its
        /// handshake. Its terrain detail textures and height bands describe that region's ground.
        /// </summary>
        public Protocol.Wire.SimRegionHandshake? GetHandshake(ulong regionHandle)
        {
            return _client.GetConnectedSession().GetRegionHandshakeForRegion(regionHandle);
        }

        /// <summary>
        /// The ExtEnvironment day cycle for one connected region, or null before that region's document
        /// loads. Sky and water settings are per region.
        /// </summary>
        public Protocol.Http.EnvironmentSettings? GetEnvironment(ulong regionHandle)
        {
            return _client.GetConnectedSession().GetEnvironmentForRegion(regionHandle);
        }

        /// <summary>
        /// Resolves a region UUID to its handle through the landmark path. A null id returns zero, the active region and
        /// replies from the last ten minutes resolve locally, and one request is shared by concurrent callers.
        /// </summary>
        public Task<ulong> GetHandleAsync(Guid regionId, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionHandleAsync(regionId, cancellationToken);
        }

        /// <summary>
        /// Sends one EstateOwnerMessage command (llfloaterregioninfo.cpp:855-886) for the active or an explicit
        /// region circuit. The agent must be the region owner or an estate manager, matching canManageEstate
        /// (the viewer's god branch has no headless equivalent). The TransactionID is null and an empty
        /// parameter list still sends one empty Parameter row; a null invoice is allowed and is what the
        /// viewer's godlike/telehub requests use. Replies are published as
        /// <see cref="EstateOwnerMessageReceivedEvent"/> and callers match them by <paramref name="invoice"/>.
        /// The individual estate tools (region settings, restart, telehub, terrain, …) are not modeled here.
        /// </summary>
        public Task SendEstateCommandAsync(string method, Guid invoice, IReadOnlyList<string>? parameters = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(method))
            {
                throw new ArgumentException("An estate method is required.", nameof(method));
            }

            return _client.GetConnectedSession().SendEstateCommandAsync(regionHandle, method, invoice, parameters ?? Array.Empty<string>(), cancellationToken);
        }

        /// <summary>
        /// Sends the viewer's godlike/estate "telehub" "info ui" request with a null invoice and waits for the
        /// TelehubInfo reply (llfloatertelehub.cpp:164-167; llselectmgr.cpp:2997-3047). A region with no telehub
        /// resolves null and clears the cached value. Only the active region is supported because TelehubInfo
        /// is handled on the main circuit. Requires region-owner or estate-manager rights.
        /// </summary>
        public Task<RegionTelehub?> RequestTelehubInfoAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RequestTelehubInfoAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Connects the telehub at a selected object (llfloatertelehub.cpp:169-172): "telehub" "connect" plus the
        /// object's local id when supplied, matching the viewer's selected-root parameter.
        /// </summary>
        public Task ConnectTelehubAsync(int? objectLocalId = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ValidateTelehubObjectId(objectLocalId);
            return _client.GetConnectedSession().ConnectTelehubAsync(regionHandle, objectLocalId, cancellationToken);
        }

        /// <summary>Disconnects the telehub with "telehub" "delete" (llfloatertelehub.cpp:174-177).</summary>
        public Task DisconnectTelehubAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().DisconnectTelehubAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Adds a spawn point at a selected object (llfloatertelehub.cpp:179-183): "telehub" "spawnpoint add"
        /// plus the object's local id when supplied.
        /// </summary>
        public Task AddTelehubSpawnPointAsync(int? objectLocalId = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            ValidateTelehubObjectId(objectLocalId);
            return _client.GetConnectedSession().AddTelehubSpawnPointAsync(regionHandle, objectLocalId, cancellationToken);
        }

        /// <summary>
        /// Removes the indexed spawn point (llfloatertelehub.cpp:185-222) with "telehub"
        /// "spawnpoint remove" and the decimal index.
        /// </summary>
        public Task RemoveTelehubSpawnPointAsync(int spawnPointIndex, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            if (spawnPointIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(spawnPointIndex), spawnPointIndex, "The spawn point index must be non-negative.");
            }

            return _client.GetConnectedSession().RemoveTelehubSpawnPointAsync(regionHandle, spawnPointIndex, cancellationToken);
        }

        private static void ValidateTelehubObjectId(int? objectLocalId)
        {
            if (objectLocalId is <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(objectLocalId), objectLocalId, "The object local id must be positive.");
            }
        }

        /// <summary>
        /// Downloads the active region's RAW terrain file (llfloaterregioninfo.cpp:2115-2127): registers the viewer
        /// file name for the expected InitiateDownload, sends the estate "terrain" "download filename" command, and
        /// requests the simulator file with LL_PATH_NONE (llviewermessage.cpp:6758-6769). Returns the exact file bytes
        /// without writing to disk. Requires region-owner or estate-manager rights.
        /// </summary>
        public Task<byte[]> DownloadRawTerrainAsync(string viewerFilename, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(viewerFilename);
            return _client.GetConnectedSession().DownloadRawTerrainAsync(viewerFilename, cancellationToken);
        }

        /// <summary>
        /// Uploads a RAW terrain file to the active region (llfloaterregioninfo.cpp:2128-2150): registers the content
        /// for the simulator's RequestXfer, sends the estate "terrain" "upload filename" command, and completes when the
        /// simulator confirms the last xfer packet. The viewer's file picker is replaced by the caller-supplied name and
        /// bytes. Requires region-owner or estate-manager rights.
        /// </summary>
        public Task UploadRawTerrainAsync(string fileName, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return _client.GetConnectedSession().UploadRawTerrainAsync(fileName, content, cancellationToken);
        }

        /// <summary>
        /// Requests the estate record with EstateOwnerMessage "getinfo" and resolves the matching "estateupdateinfo"
        /// reply (llfloaterregioninfo.cpp:2405-2420; llestateinfomodel.cpp:94-110). Requires region-owner or
        /// estate-manager rights. The last parsed record is also exposed as <see cref="EstateInfo"/>.
        /// </summary>
        public Task<EstateInfo> RequestEstateInfoAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RequestEstateInfoAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Sends the dataserver fallback for LLEstateInfoModel::sendEstateInfo (llestateinfomodel.cpp:182-222):
        /// estate name, flags and the fixed-sun hour scaled by 1024.
        /// </summary>
        public Task SetEstateInfoAsync(string name, uint flags, float sunHour, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetEstateInfoAsync(regionHandle, name, flags, sunHour, cancellationToken);
        }

        /// <summary>
        /// Sends the General tab's EstateOwnerMessage "setregioninfo" body (llfloaterregioninfo.cpp:1170-1240):
        /// Y/N flags, agent limit and object bonus as six-decimal values, the access code, and the last two Y/N flags.
        /// </summary>
        public Task SetRegionInfoAsync(RegionInfoUpdate update, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetRegionInfoAsync(regionHandle, update, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "setregiondebug" with the three disable-scripts/collisions/physics flags.</summary>
        public Task SetRegionDebugAsync(bool disableScripts, bool disableCollisions, bool disablePhysics, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetRegionDebugAsync(regionHandle, disableScripts, disableCollisions, disablePhysics, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "restart" with the countdown; -1 cancels a pending restart.</summary>
        public Task RestartRegionAsync(int delaySeconds, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RestartRegionAsync(regionHandle, delaySeconds, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "kickestate" for one agent (the estate kick, not a region ban).</summary>
        public Task KickFromEstateAsync(Guid agentId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().KickFromEstateAsync(regionHandle, agentId, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "teleporthomeuser" with the agent id and the target resident (llfloaterregioninfo.cpp:1065-1095).</summary>
        public Task TeleportHomeUserAsync(Guid agentId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().TeleportHomeUserAsync(regionHandle, agentId, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "teleporthomeallusers" with the requesting agent id (historical method name).</summary>
        public Task TeleportHomeAllUsersAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().TeleportHomeAllUsersAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Sends EstateOwnerMessage "simulatormessage" (llfloaterregioninfo.cpp:1125-1155) with the viewer's
        /// -1/-1 grid coordinates, the agent id, the sender name and the text. The sender name is resolved through
        /// UUIDNameRequest when not supplied.
        /// </summary>
        public Task SendSimulatorMessageAsync(string text, string? senderName = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendSimulatorMessageAsync(regionHandle, text, senderName, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "instantmessage" with the sender name and text (llfloaterregioninfo.cpp:2600-2625).</summary>
        public Task SendEstateMessageAsync(string text, string? senderName = null, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendEstateMessageAsync(regionHandle, text, senderName, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "estateaccessdelta" with the agent id, the ESTATE_ACCESS_* operation flags and
        /// the target agent or group id (llfloaterregioninfo.cpp:4075-4110).</summary>
        public Task SetEstateAccessAsync(EstateAccessChange change, Guid targetId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetEstateAccessAsync(regionHandle, change, targetId, cancellationToken);
        }

        /// <summary>
        /// Reads the estate's allowed/banned residents, allowed groups and managers through the EstateAccess
        /// capability (llfloaterregioninfo.cpp:4120-4245). Requires region-owner or estate-manager rights.
        /// </summary>
        public Task<EstateAccessLists> GetEstateAccessAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetEstateAccessAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Reads the region restart schedule through the RegionSchedule capability, or null when no schedule is set
        /// (llfloaterregionrestartschedule.cpp:264-365). Requires region-owner or estate-manager rights.
        /// </summary>
        public Task<RegionRestartSchedule?> GetRegionRestartScheduleAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionRestartScheduleAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Writes the region restart schedule through the RegionSchedule capability: all seven days become type "D",
        /// fewer days type "W" with the uppercase SMTWRFA mask, and an empty mask clears the schedule
        /// (llfloaterregionrestartschedule.cpp:143-198). Requires region-owner or estate-manager rights.
        /// </summary>
        public Task SetRegionRestartScheduleAsync(RegionRestartSchedule schedule, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetRegionRestartScheduleAsync(regionHandle, schedule, cancellationToken);
        }

        /// <summary>
        /// Runs a region debug-console command (llfloaterregiondebugconsole.cpp:136-166). SimConsoleAsync is preferred;
        /// its reply arrives later as <see cref="SimConsoleResponseEvent"/>. The legacy SimConsole fallback returns the
        /// reply text directly in <see cref="SimConsoleResult.Text"/>. Requires region-owner or estate-manager rights.
        /// </summary>
        public Task<SimConsoleResult> RunConsoleCommandAsync(string command, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RunConsoleCommandAsync(regionHandle, command, cancellationToken);
        }

        /// <summary>
        /// Sends EstateOwnerMessage "estateexperiencedelta" with the agent id, the ESTATE_EXPERIENCE_* flags and the
        /// experience id (llfloaterregioninfo.cpp:3200-3220).
        /// </summary>
        public Task SetEstateExperienceAsync(EstateExperienceChange change, Guid experienceId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetEstateExperienceAsync(regionHandle, change, experienceId, cancellationToken);
        }

        /// <summary>Sends EstateOwnerMessage "estatechangecovenantid" with the covenant asset id (llfloaterregioninfo.cpp:2885-2910).</summary>
        public Task SetEstateCovenantAsync(Guid covenantId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SetEstateCovenantAsync(regionHandle, covenantId, cancellationToken);
        }

        /// <summary>
        /// Sends EstateOwnerMessage "estateobjectreturn" with the SWD_* flags and the target owner id, i.e. return an
        /// agent's objects across the whole estate (llfloaterregioninfo.cpp:1358-1378).
        /// </summary>
        public Task ReturnEstateObjectsAsync(EstateObjectReturnFlags flags, Guid ownerId, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().ReturnEstateObjectsAsync(regionHandle, flags, ownerId, cancellationToken);
        }

        /// <summary>Requests the top-colliders report with EstateOwnerMessage "colliders" "1"; the reply is LandStatReply.</summary>
        public Task RequestTopCollidersAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RequestTopCollidersAsync(regionHandle, cancellationToken);
        }

        /// <summary>Requests the top-scripts report with EstateOwnerMessage "scripts" "6"; the reply is LandStatReply.</summary>
        public Task RequestTopScriptsAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RequestTopScriptsAsync(regionHandle, cancellationToken);
        }

        /// <summary>Bakes the current terrain heights with EstateOwnerMessage "terrain" "bake".</summary>
        public Task BakeTerrainAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().BakeTerrainAsync(regionHandle, cancellationToken);
        }

        /// <summary>
        /// Sends the terrain texture detail rows as EstateOwnerMessage "texturedetail" parameters "index uuid"
        /// (llfloaterregioninfo.cpp:2000-2010). Follow with the heights and <see cref="CommitTerrainTexturesAsync"/>.
        /// </summary>
        public Task SendTerrainTextureDetailAsync(IReadOnlyList<(int Index, Guid AssetId)> textures, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendTerrainTextureDetailAsync(regionHandle, textures, cancellationToken);
        }

        /// <summary>
        /// Sends the four terrain height parameters as EstateOwnerMessage "textureheights" rows "corner start range"
        /// with six-decimal values (llfloaterregioninfo.cpp:2012-2023).
        /// </summary>
        public Task SendTerrainTextureHeightsAsync(IReadOnlyList<(int Corner, float Start, float Range)> heights, ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().SendTerrainTextureHeightsAsync(regionHandle, heights, cancellationToken);
        }

        /// <summary>Commits the preceding terrain texture detail/height rows with EstateOwnerMessage "texturecommit".</summary>
        public Task CommitTerrainTexturesAsync(ulong regionHandle = 0, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().CommitTerrainTexturesAsync(regionHandle, cancellationToken);
        }
        /// <summary>
        /// The region handshake snapshot: sim owner, estate-manager flag, water height, colo and product strings, and the
        /// protocol bits. Optional blocks the simulator omits stay null.
        /// </summary>
        public Protocol.Wire.SimRegionHandshake? Handshake => _client.GetConnectedSession().Handshake;

        /// <summary>The last economy values the region published, or null before the first EconomyData.</summary>
        public RegionEconomy? Economy => _client.GetConnectedSession().Economy;

        /// <summary>The region telehub, or null when the region has none or has not reported one.</summary>
        public RegionTelehub? Telehub => _client.GetConnectedSession().Telehub;

        /// <summary>The last "estateupdateinfo" record, or null before one arrives.</summary>
        public EstateInfo? EstateInfo => _client.GetConnectedSession().EstateInfo;

        /// <summary>The last health percentage the simulator published (HealthMessage), or null before the first one.</summary>
        public float? Health => _client.GetConnectedSession().Health;

        /// <summary>The agent region's version channel (AgentMovementComplete SimData.ChannelVersion), or null before arrival.</summary>
        public string? ChannelVersion => _client.GetConnectedSession().ChannelVersion;

        /// <summary>True while the simulator reports the agent as frozen (ViewerFrozenMessage).</summary>
        public bool IsFrozen => _client.GetConnectedSession().IsFrozen;
    }
}

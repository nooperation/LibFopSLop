using System.Globalization;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One terrain detail texture, 1 (low) to 4 (high) (panel_region_terrain.xml height_text_lbl..4).</summary>
    public sealed class RegionTerrainTexture : ObservableObject
    {
        private Bitmap? _swatch;

        public RegionTerrainTexture(int index, Guid textureId)
        {
            Index = index;
            TextureId = textureId;
        }

        public int Index { get; }
        public string Label => Index switch { 0 => "1 (Low)", 3 => "4 (High)", _ => (Index + 1).ToString(CultureInfo.CurrentCulture) };
        public Guid TextureId { get; }
        public string TextureText => TextureId == Guid.Empty ? "(none)" : TextureId.ToString("D");
        public Bitmap? Swatch { get => _swatch; set => SetProperty(ref _swatch, value); }
    }

    /// <summary>
    /// One region corner's texture elevation range: LOW is texture 1's maximum height, HIGH texture 4's minimum
    /// (height_start_spin_N / height_range_spin_N; corners 0 SW, 1 NW, 2 SE, 3 NE).
    /// </summary>
    public sealed record RegionElevationRange(int Corner, string Name, string Low, string High)
    {
        internal static readonly string[] CornerNames = ["Southwest", "Northwest", "Southeast", "Northeast"];
    }

    /// <summary>
    /// Region details (RI1, <c>LLFloaterRegionInfo</c>, llfloaterregioninfo.cpp:420-580 processRegionInfo, :1769
    /// LLPanelRegionTerrainInfo::refreshFromRegion, :2636 LLPanelEstateCovenant::refreshFromRegion). Read only: the
    /// official tabs are disabled read-outs without estate rights, and this window never sends an estate change. Data comes
    /// from one RequestRegionInfo reply, the region handshake (terrain textures and heights), AgentMovementComplete's
    /// channel version and the estate covenant.
    /// </summary>
    public sealed class RegionDetailsViewModel : ObservableObject
    {
        // llregionflags.h
        internal const ulong AllowDamage = 1UL << 0;
        internal const ulong BlockTerraformFlag = 1UL << 6;
        internal const ulong BlockLandResell = 1UL << 7;
        internal const ulong SkipCollisions = 1UL << 12;
        internal const ulong SkipScripts = 1UL << 13;
        internal const ulong SkipPhysics = 1UL << 14;
        internal const ulong BlockFlyFlag = 1UL << 19;
        internal const ulong RestrictPushObject = 1UL << 22;
        internal const ulong AllowParcelChanges = 1UL << 26;
        internal const ulong BlockFlyOverFlag = 1UL << 27;
        internal const ulong BlockParcelSearchFlag = 1UL << 29;

        private readonly MainViewModel _owner;
        private int _generation;
        private Task? _refresh;
        private SimRegionInfo? _info;
        private ulong _flags;
        private string _regionName = "-";
        private string _regionType = "-";
        private string _version = "-";
        private string _estateId = "-";
        private string _gridPosition = "-";
        private string _agentLimit = "-";
        private string _objectBonus = "-";
        private string _maturity = "-";
        private string _waterHeight = "-";
        private string _terrainRaiseLimit = "-";
        private string _terrainLowerLimit = "-";
        private string _estateName = "-";
        private string _estateOwner = "-";
        private Guid _estateOwnerId;
        private string _covenantModified = string.Empty;
        private string _covenantText = string.Empty;
        private string _status = string.Empty;
        private IReadOnlyList<RegionTerrainTexture> _terrainTextures = [];
        private IReadOnlyList<RegionElevationRange> _elevationRanges = [];

        public RegionDetailsViewModel(MainViewModel owner)
        {
            _owner = owner;
        }

        public string RegionName { get => _regionName; private set => SetProperty(ref _regionName, value); }
        public string RegionType { get => _regionType; private set => SetProperty(ref _regionType, value); }
        public string Version { get => _version; private set => SetProperty(ref _version, value); }
        public string EstateId { get => _estateId; private set => SetProperty(ref _estateId, value); }
        public string GridPosition { get => _gridPosition; private set => SetProperty(ref _gridPosition, value); }
        public string AgentLimit { get => _agentLimit; private set => SetProperty(ref _agentLimit, value); }
        public string ObjectBonus { get => _objectBonus; private set => SetProperty(ref _objectBonus, value); }
        public string Maturity { get => _maturity; private set => SetProperty(ref _maturity, value); }
        public string WaterHeight { get => _waterHeight; private set => SetProperty(ref _waterHeight, value); }
        public string TerrainRaiseLimit { get => _terrainRaiseLimit; private set => SetProperty(ref _terrainRaiseLimit, value); }
        public string TerrainLowerLimit { get => _terrainLowerLimit; private set => SetProperty(ref _terrainLowerLimit, value); }
        public string EstateName { get => _estateName; private set => SetProperty(ref _estateName, value); }
        public string EstateOwner { get => _estateOwner; private set => SetProperty(ref _estateOwner, value); }
        public string CovenantModified { get => _covenantModified; private set => SetProperty(ref _covenantModified, value); }
        public string CovenantText { get => _covenantText; private set => SetProperty(ref _covenantText, value); }
        public string Status { get => _status; private set => SetProperty(ref _status, value); }
        public IReadOnlyList<RegionTerrainTexture> TerrainTextures { get => _terrainTextures; private set => SetProperty(ref _terrainTextures, value); }
        public IReadOnlyList<RegionElevationRange> ElevationRanges { get => _elevationRanges; private set => SetProperty(ref _elevationRanges, value); }

        /// <summary>The combat settings (llfloatercombatsettings.cpp, llregionflags.h:114-116); a region without them tells only whether damage is on.</summary>
        public bool HasCombatSettings => _info?.CombatFlags is not null;
        public string CombatStatus => _info is null ? "-" : AllowDamageSet ? "Combat is enabled" : "Combat is disabled";
        public bool RestrictCombatLog => HasCombatFlag(0x2);
        public bool AllowDamageAdjust => HasCombatFlag(0x1);
        public bool RestoreHealth => HasCombatFlag(0x4);
        public string OnDeath => DescribeDeath(_info?.OnDeath);
        public string DamageThrottle => Amount(_info?.DamageThrottle, "a second", "No limit");
        public string DamageLimit => Amount(_info?.DamageLimit, "a hit", "No limit");
        public string HealthRegeneration => Amount(_info?.RegenerationRate, "a second");
        public string InvulnerabilityTime => Amount(_info?.InvulnerabilityTime, "seconds");

        /// <summary>How far chat carries (RegionInfo5); null when the region does not tell.</summary>
        public string ChatRanges => _info is { ChatWhisperRange: { } whisper, ChatNormalRange: { } normal, ChatShoutRange: { } shout }
            ? string.Create(CultureInfo.CurrentCulture, $"whisper {whisper:0.#} m, say {normal:0.#} m, shout {shout:0.#} m")
            : "-";

        public bool BlockTerraform => Has(BlockTerraformFlag);
        public bool BlockFly => Has(BlockFlyFlag);
        public bool BlockFlyOver => Has(BlockFlyOverFlag);
        public bool AllowDamageSet => Has(AllowDamage);
        public bool RestrictPushing => Has(RestrictPushObject);
        public bool AllowLandResell => _info is not null && Has(BlockLandResell) == false;
        public bool AllowJoinDivide => Has(AllowParcelChanges);
        public bool BlockSearch => Has(BlockParcelSearchFlag);
        public bool DisableScripts => Has(SkipScripts);
        public bool DisableCollisions => Has(SkipCollisions);
        public bool DisablePhysics => Has(SkipPhysics);

        /// <summary>The covenant tab's resale and join/subdivide clauses (panel_region_covenant.xml strings).</summary>
        public string ResellableClause => _info is null
            ? string.Empty
            : Has(BlockLandResell) ? "Purchased land in this region may not be resold." : "Purchased land in this region may be resold.";

        public string ChangeableClause => _info is null
            ? string.Empty
            : Has(AllowParcelChanges)
                ? "Purchased land in this region may be joined or subdivided."
                : "Purchased land in this region may not be joined or subdivided.";

        /// <summary>Re-reads every tab. A refresh already in flight is shared: the simulator answers one RegionInfo request at a time.</summary>
        public Task RefreshAsync()
        {
            if (_refresh is { IsCompleted: false } running)
            {
                return running;
            }

            return _refresh = RefreshCoreAsync();
        }

        private async Task RefreshCoreAsync()
        {
            var generation = ++_generation;
            if (_owner.Client is not { } client)
            {
                Status = "Not connected.";
                return;
            }

            Status = "Requesting region info…";
            ApplyHandshake(client);
            try
            {
                var info = await client.Diagnostics.GetRegionInfoAsync().ConfigureAwait(true);
                if (generation != _generation)
                {
                    return;
                }

                ApplyRegionInfo(info, client.Regions.ChannelVersion, client.Regions.Current?.Handle ?? 0);
                Status = string.Empty;
            }
            catch (Exception exception) when (exception is RegionDiagnosticsException or InvalidOperationException or OperationCanceledException)
            {
                Status = $"Region info unavailable: {exception.Message}";
            }

            await LoadCovenantAsync(client, generation).ConfigureAwait(true);
            DiagnosticsHub.Record("region-details", "Region details refreshed.", Snapshot());
        }

        public object Snapshot() => new
        {
            RegionName,
            RegionType,
            Version,
            EstateId,
            GridPosition,
            AgentLimit,
            ObjectBonus,
            Maturity,
            flags = _flags,
            BlockTerraform,
            BlockFly,
            BlockFlyOver,
            AllowDamage = AllowDamageSet,
            RestrictPushing,
            AllowLandResell,
            AllowJoinDivide,
            BlockSearch,
            DisableScripts,
            DisableCollisions,
            DisablePhysics,
            WaterHeight,
            TerrainRaiseLimit,
            TerrainLowerLimit,
            terrainTextures = TerrainTextures.Select(texture => new { texture.Index, texture.TextureId, swatch = texture.Swatch is not null }),
            ElevationRanges,
            EstateName,
            EstateOwner,
            estateOwnerId = _estateOwnerId,
            CovenantModified,
            covenantLength = CovenantText.Length,
            ResellableClause,
            ChangeableClause,
            ChatRanges,
            HasCombatSettings,
            CombatStatus,
            RestrictCombatLog,
            AllowDamageAdjust,
            RestoreHealth,
            OnDeath,
            DamageThrottle,
            DamageLimit,
            HealthRegeneration,
            InvulnerabilityTime,
            Status,
        };

        internal void ApplyRegionInfo(SimRegionInfo info, string? channelVersion, ulong regionHandle)
        {
            _info = info;
            _flags = info.RegionFlagsExtended ?? info.RegionFlags;
            RegionName = info.SimName;
            RegionType = string.IsNullOrEmpty(info.ProductName) ? "Unknown" : info.ProductName;
            Version = string.IsNullOrEmpty(channelVersion) ? "-" : channelVersion;
            EstateId = info.EstateId.ToString(CultureInfo.CurrentCulture);
            GridPosition = regionHandle == 0
                ? "-"
                : string.Create(CultureInfo.CurrentCulture, $"{(regionHandle >> 32) / 256}, {(regionHandle & 0xFFFFFFFF) / 256}");
            var limit = info.MaxAgents32 ?? info.MaxAgents;
            AgentLimit = info.HardMaxAgents is { } hard
                ? string.Create(CultureInfo.CurrentCulture, $"{limit} (max {hard})")
                : limit.ToString(CultureInfo.CurrentCulture);
            ObjectBonus = info.ObjectBonusFactor.ToString("0.00", CultureInfo.CurrentCulture);
            var access = MainViewModel.SimAccessName(info.SimAccess);
            Maturity = access.Length == 0 ? "-" : access;
            WaterHeight = info.WaterHeight.ToString("0.0", CultureInfo.CurrentCulture);
            TerrainRaiseLimit = info.TerrainRaiseLimit.ToString("0.0", CultureInfo.CurrentCulture);
            TerrainLowerLimit = info.TerrainLowerLimit.ToString("0.0", CultureInfo.CurrentCulture);
            foreach (var name in new[]
            {
                nameof(BlockTerraform), nameof(BlockFly), nameof(BlockFlyOver), nameof(AllowDamageSet), nameof(RestrictPushing),
                nameof(AllowLandResell), nameof(AllowJoinDivide), nameof(BlockSearch), nameof(DisableScripts),
                nameof(DisableCollisions), nameof(DisablePhysics), nameof(ResellableClause), nameof(ChangeableClause),
                nameof(ChatRanges), nameof(HasCombatSettings), nameof(CombatStatus), nameof(RestrictCombatLog), nameof(AllowDamageAdjust),
                nameof(RestoreHealth), nameof(OnDeath), nameof(DamageThrottle), nameof(DamageLimit), nameof(HealthRegeneration),
                nameof(InvulnerabilityTime),
            })
            {
                OnPropertyChanged(name);
            }
        }

        /// <summary>covenant_last_modified + "[weekday] [month] [day] [hour]:[min]:[sec] [year]", or "never" for 0.</summary>
        internal static string FormatCovenantModified(uint timestamp) => timestamp == 0
            ? "Last Modified: never"
            : "Last Modified: " + DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime().ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.CurrentCulture);

        /// <summary>RegionNoCovenant for mainland (null estate owner), RegionNoCovenantOtherOwner otherwise (llviewermessage.cpp:6886-6894).</summary>
        internal static string NoCovenantText(Guid estateOwnerId) => estateOwnerId == Guid.Empty
            ? "There is no Covenant provided for this Estate."
            : "There is no Covenant provided for this Estate. The land on this estate is being sold by the Estate owner, not Linden Lab.  Please contact the Estate Owner for sales details.";

        /// <summary>The On Death choices of floater_combat_settings.xml.</summary>
        internal static string DescribeDeath(byte? action)
        {
            return action switch
            {
                null => "-",
                0 => "Teleport Home",
                1 => "Parcel Landing Point",
                2 => "Region Telehub",
                3 => "No Action",
                { } other => string.Create(CultureInfo.CurrentCulture, $"Unknown ({other})"),
            };
        }

        private static string Amount(float? value, string unit, string? zero = null)
        {
            if (value == 0 && zero is not null)
            {
                return zero;
            }

            return value is { } known ? string.Create(CultureInfo.CurrentCulture, $"{known:0.##} {unit}") : "-";
        }

        private bool HasCombatFlag(uint flag) => ((_info?.CombatFlags ?? 0) & flag) != 0;

        private bool Has(ulong flag) => _info is not null && (_flags & flag) != 0;

        private void ApplyHandshake(SecondLifeClient client)
        {
            if (client.Regions.Handshake is not { } handshake)
            {
                return;
            }

            var (textures, ranges) = BuildTerrain(handshake);
            TerrainTextures = textures;
            ElevationRanges = ranges;
            foreach (var texture in textures)
            {
                _ = LoadSwatchAsync(texture);
            }
        }

        /// <summary>
        /// The handshake carries TerrainBase0-3 then TerrainDetail0-3; the panel shows the detail ids (getDetailAssetID).
        /// Heights are four starts then four ranges, one pair per corner.
        /// </summary>
        internal static (IReadOnlyList<RegionTerrainTexture> Textures, IReadOnlyList<RegionElevationRange> Ranges) BuildTerrain(SimRegionHandshake handshake)
        {
            var textures = new RegionTerrainTexture[4];
            var ranges = new RegionElevationRange[4];
            for (var index = 0; index < 4; index++)
            {
                textures[index] = new RegionTerrainTexture(
                    index,
                    index + 4 < handshake.TerrainTextureIds.Count ? handshake.TerrainTextureIds[index + 4] : Guid.Empty);
                var low = index < handshake.TerrainHeightStarts.Count ? handshake.TerrainHeightStarts[index] : 0f;
                var high = index < handshake.TerrainHeightRanges.Count ? handshake.TerrainHeightRanges[index] : 0f;
                ranges[index] = new RegionElevationRange(
                    index,
                    RegionElevationRange.CornerNames[index],
                    low.ToString("0.0", CultureInfo.CurrentCulture),
                    high.ToString("0.0", CultureInfo.CurrentCulture));
            }

            return (textures, ranges);
        }

        private async Task LoadSwatchAsync(RegionTerrainTexture texture)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                texture.Swatch = await _owner.LoadTextureThumbnailAsync(texture.TextureId, timeout.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task LoadCovenantAsync(SecondLifeClient client, int generation)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                var covenant = await client.Parcels.GetCovenantAsync(timeout.Token).ConfigureAwait(true);
                if (generation != _generation)
                {
                    return;
                }

                EstateName = covenant.EstateName.Length == 0 ? "-" : covenant.EstateName;
                _estateOwnerId = covenant.EstateOwnerId;
                CovenantModified = FormatCovenantModified(covenant.CovenantTimestamp);
                CovenantText = covenant.HasCovenant
                    ? await client.Parcels.GetCovenantTextAsync(timeout.Token).ConfigureAwait(true) ?? string.Empty
                    : NoCovenantText(covenant.EstateOwnerId);
                if (covenant.EstateOwnerId != Guid.Empty)
                {
                    var name = await client.Names.ResolveAgentNameAsync(covenant.EstateOwnerId, timeout.Token).ConfigureAwait(true);
                    if (generation == _generation)
                    {
                        EstateOwner = name.FullName;
                    }
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException or GridException)
            {
                if (generation == _generation && CovenantText.Length == 0)
                {
                    CovenantText = $"The covenant could not be loaded: {exception.Message}";
                }
            }
        }
    }
}

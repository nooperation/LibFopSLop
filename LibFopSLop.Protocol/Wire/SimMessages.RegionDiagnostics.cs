using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>RegionInfo (Low 142) core fields from the region/estate floater, read-only.</summary>
    public sealed record SimRegionInfo(
        string SimName,
        uint EstateId,
        uint ParentEstateId,
        uint RegionFlags,
        byte SimAccess,
        byte MaxAgents,
        float BillableFactor,
        float ObjectBonusFactor,
        float WaterHeight,
        float TerrainRaiseLimit,
        float TerrainLowerLimit,
        int PricePerMetre,
        int RedirectGridX,
        int RedirectGridY,
        bool UseEstateSun,
        float SunHour)
    {
        public string? ProductSku { get; init; }
        public string? ProductName { get; init; }
        public uint? MaxAgents32 { get; init; }
        public uint? HardMaxAgents { get; init; }
        public uint? HardMaxObjects { get; init; }
        public ulong? RegionFlagsExtended { get; init; }

        /// <summary>RegionInfo5 chat ranges, present when the region publishes them (llfloatergodtools.cpp:251-272).</summary>
        public float? ChatWhisperRange { get; init; }
        public float? ChatNormalRange { get; init; }
        public float? ChatShoutRange { get; init; }
        public float? ChatWhisperOffset { get; init; }
        public float? ChatNormalOffset { get; init; }
        public float? ChatShoutOffset { get; init; }
        public uint? ChatFlags { get; init; }

        /// <summary>CombatSettings trailing block, when the region publishes one.</summary>
        public uint? CombatFlags { get; init; }
        public byte? OnDeath { get; init; }
        public float? DamageThrottle { get; init; }
        public float? RegenerationRate { get; init; }
        public float? InvulnerabilityTime { get; init; }
        public float? DamageLimit { get; init; }

        public override string ToString()
        {
            return nameof(SimRegionInfo);
        }
    }

    /// <summary>SimStats (Low 140): periodic region performance counters and object capacity.</summary>
    public sealed record SimStats(uint RegionX, uint RegionY, uint RegionFlags, uint ObjectCapacity, IReadOnlyDictionary<uint, float> Stats, int? Pid, ulong? RegionFlagsExtended)
    {
        public override string ToString()
        {
            return nameof(SimStats);
        }
    }

    /// <summary>SimulatorViewerTimeMessage (Low 150): world clock and sun direction.</summary>
    public sealed record SimWorldTime(ulong UsecSinceStart, uint SecPerDay, uint SecPerYear, Vector3 SunDirection, float SunPhase, Vector3 SunAngularVelocity)
    {
        public override string ToString()
        {
            return nameof(SimWorldTime);
        }
    }

    public static partial class SimMessages
    {
        internal static byte[] RequestRegionInfo(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        internal static bool TryReadRegionInfo(ReadOnlySpan<byte> body, out SimRegionInfo info)
        {
            info = default!;
            // AgentData echoes agent and session for this reply.
            if (body.Length < AgentDataSize)
            {
                return false;
            }

            var reader = new FieldReader(body[AgentDataSize..]);

            if (reader.TryString8(out var simName) == false
                || reader.TryUInt32(out var estateId) == false
                || reader.TryUInt32(out var parentEstateId) == false
                || reader.TryUInt32(out var regionFlags) == false
                || reader.TryUInt8(out var simAccess) == false
                || reader.TryUInt8(out var maxAgents) == false
                || reader.TryFloat32(out var billableFactor) == false
                || reader.TryFloat32(out var objectBonus) == false
                || reader.TryFloat32(out var waterHeight) == false
                || reader.TryFloat32(out var terrainRaise) == false
                || reader.TryFloat32(out var terrainLower) == false
                || reader.TryInt32(out var pricePerMetre) == false
                || reader.TryInt32(out var redirectX) == false
                || reader.TryInt32(out var redirectY) == false
                || reader.TryUInt8(out var useEstateSun) == false
                || reader.TryFloat32(out var sunHour) == false)
            {
                return false;
            }

            var core = new SimRegionInfo(
                simName,
                estateId,
                parentEstateId,
                regionFlags,
                simAccess,
                maxAgents,
                billableFactor,
                objectBonus,
                waterHeight,
                terrainRaise,
                terrainLower,
                pricePerMetre,
                redirectX,
                redirectY,
                useEstateSun != 0,
                sunHour);

            // Optional trailing blocks are present in template order; each is parsed only if it can be read cleanly.
            var info2 = ReadRegionInfoProduct(ref reader, out var sku, out var name, out var maxAgents32, out var hardMaxAgents, out var hardMaxObjects);
            if (info2 == true)
            {
                core = core with
                {
                    ProductSku = sku,
                    ProductName = name,
                    MaxAgents32 = maxAgents32,
                    HardMaxAgents = hardMaxAgents,
                    HardMaxObjects = hardMaxObjects,
                };
            }

            var extended = ReadFlagList(ref reader, out var flagsExtended);
            if (extended == true && flagsExtended.Count == 1)
            {
                core = core with { RegionFlagsExtended = flagsExtended[0] };
            }

            // Trailing variable blocks are optional and may be absent; each is probed on a copy first.
            var probe = reader;
            if (TryReadRegionInfo5(ref probe, out var chat) && IsBlockBoundary(probe))
            {
                reader = probe;
                core = core with
                {
                    ChatWhisperRange = chat.WhisperRange,
                    ChatNormalRange = chat.NormalRange,
                    ChatShoutRange = chat.ShoutRange,
                    ChatWhisperOffset = chat.WhisperOffset,
                    ChatNormalOffset = chat.NormalOffset,
                    ChatShoutOffset = chat.ShoutOffset,
                    ChatFlags = chat.Flags,
                };
            }

            else
            {
                SkipEmptyBlock(ref reader);
            }

            probe = reader;
            if (TryReadCombatSettings(ref probe, out var combat) && IsBlockBoundary(probe))
            {
                reader = probe;
                core = core with
                {
                    CombatFlags = combat.Flags,
                    OnDeath = combat.OnDeath,
                    DamageThrottle = combat.DamageThrottle,
                    RegenerationRate = combat.RegenerationRate,
                    InvulnerabilityTime = combat.InvulnerabilityTime,
                    DamageLimit = combat.DamageLimit,
                };
            }

            info = core;
            return true;
        }

        private static bool TryReadRegionInfo5(
            ref FieldReader reader,
            out (float WhisperRange, float NormalRange, float ShoutRange, float WhisperOffset, float NormalOffset, float ShoutOffset, uint Flags) chat)
        {
            chat = default;
            // RegionInfo5 is a variable block; an absent or truncated block leaves the values null.
            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            if (count != 1)
            {
                // Skip an unexpected block count rather than misreading the trailing fields.
                return false;
            }

            if (reader.TryFloat32(out var whisperRange) == false
                || reader.TryFloat32(out var normalRange) == false
                || reader.TryFloat32(out var shoutRange) == false
                || reader.TryFloat32(out var whisperOffset) == false
                || reader.TryFloat32(out var normalOffset) == false
                || reader.TryFloat32(out var shoutOffset) == false
                || reader.TryUInt32(out var flags) == false)
            {
                return false;
            }

            chat = (whisperRange, normalRange, shoutRange, whisperOffset, normalOffset, shoutOffset, flags);
            return true;
        }

        private static bool TryReadCombatSettings(
            ref FieldReader reader,
            out (uint Flags, byte OnDeath, float DamageThrottle, float RegenerationRate, float InvulnerabilityTime, float DamageLimit) combat)
        {
            combat = default;
            if (reader.TryBlockCount(out var count) == false || count != 1)
            {
                return false;
            }

            if (reader.TryUInt32(out var flags) == false
                || reader.TryUInt8(out var onDeath) == false
                || reader.TryFloat32(out var throttle) == false
                || reader.TryFloat32(out var regeneration) == false
                || reader.TryFloat32(out var invulnerability) == false
                || reader.TryFloat32(out var damageLimit) == false)
            {
                return false;
            }

            combat = (flags, onDeath, throttle, regeneration, invulnerability, damageLimit);
            return true;
        }

        // A region without chat ranges can still tell its combat settings behind them.
        private static void SkipEmptyBlock(ref FieldReader reader)
        {
            var probe = reader;
            if (probe.TryBlockCount(out var count) == true && count == 0)
            {
                reader = probe;
            }
        }

        private static bool IsBlockBoundary(FieldReader reader)
        {
            // A valid boundary is the end of the body or a plausible block count byte.
            if (reader.AtEnd == true)
            {
                return true;
            }

            var peek = reader;
            return peek.TryBlockCount(out var count) == true && count <= 8;
        }

        private static bool ReadRegionInfoProduct(ref FieldReader reader, out string? sku, out string? name, out uint? maxAgents, out uint? hardMaxAgents, out uint? hardMaxObjects)
        {
            sku = null;
            name = null;
            maxAgents = null;
            hardMaxAgents = null;
            hardMaxObjects = null;
            if (reader.TryString8(out var productSku) == false || reader.TryString8(out var productName) == false)
            {
                return false;
            }

            if (reader.TryUInt32(out var agents) == false
                || reader.TryUInt32(out var hardAgents) == false
                || reader.TryUInt32(out var hardObjects) == false)
            {
                return false;
            }

            sku = productSku;
            name = productName;
            maxAgents = agents;
            hardMaxAgents = hardAgents;
            hardMaxObjects = hardObjects;
            return true;
        }

        private static bool ReadFlagList(ref FieldReader reader, out IReadOnlyList<ulong> flags)
        {
            flags = Array.Empty<ulong>();
            if (reader.TryBlockCount(out var count) == false || count > 4)
            {
                return false;
            }

            var results = new ulong[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt64(out var value) == false)
                {
                    return false;
                }

                results[index] = value;
            }

            flags = results;
            return true;
        }

        internal static bool TryReadSimStats(ReadOnlySpan<byte> body, int maximumStats, out SimStats stats)
        {
            stats = default!;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var regionX) == false
                || reader.TryUInt32(out var regionY) == false
                || reader.TryUInt32(out var regionFlags) == false
                || reader.TryUInt32(out var objectCapacity) == false
                || reader.TryBlockCount(out var statCount) == false
                || statCount > maximumStats)
            {
                return false;
            }

            var values = new Dictionary<uint, float>(statCount);
            for (var index = 0; index < statCount; index++)
            {
                if (reader.TryUInt32(out var statId) == false || reader.TryFloat32(out var statValue) == false)
                {
                    return false;
                }

                values[statId] = statValue;
            }

            if (reader.TryInt32(out var pid) == false)
            {
                return false;
            }

            var extended = ReadFlagList(ref reader, out var flags);
            stats = new SimStats(regionX, regionY, regionFlags, objectCapacity, values, pid, extended && flags.Count == 1 ? flags[0] : null);
            return true;
        }

        internal static bool TryReadSimWorldTime(ReadOnlySpan<byte> body, out SimWorldTime time)
        {
            time = default!;
            var reader = new FieldReader(body);
            if (reader.TryUInt64(out var usecSinceStart) == false
                || reader.TryUInt32(out var secPerDay) == false
                || reader.TryUInt32(out var secPerYear) == false
                || reader.TryVector(out var sunDirection) == false
                || reader.TryFloat32(out var sunPhase) == false
                || reader.TryVector(out var sunAngularVelocity) == false
                || reader.Remaining != 0)
            {
                return false;
            }

            time = new SimWorldTime(usecSinceStart, secPerDay, secPerYear, sunDirection, sunPhase, sunAngularVelocity);
            return true;
        }
    }
}

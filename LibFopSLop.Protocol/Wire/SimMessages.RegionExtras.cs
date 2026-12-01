using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>EconomyData (Low 25): the simulator's published economy and upload prices for this region.</summary>
    public sealed record SimEconomyData(
        int ObjectCapacity,
        int ObjectCount,
        int PriceEnergyUnit,
        int PriceObjectClaim,
        int PricePublicObjectDecay,
        int PricePublicObjectDelete,
        int PriceParcelClaim,
        float PriceParcelClaimFactor,
        int PriceUpload,
        int PriceRentLight,
        int TeleportMinPrice,
        float TeleportPriceExponent,
        float EnergyEfficiency,
        float PriceObjectRent,
        float PriceObjectScaleFactor,
        int PriceParcelRent,
        int PriceGroupCreate)
    {
        public override string ToString()
        {
            return nameof(SimEconomyData);
        }
    }

    /// <summary>TelehubInfo (Low 10): the region telehub object, its fallback transform and the spawn points.</summary>
    public sealed record SimTelehubInfo(Guid ObjectId, string ObjectName, Vector3 Position, Quaternion Rotation, IReadOnlyList<Vector3> SpawnPoints)
    {
        public override string ToString()
        {
            return nameof(SimTelehubInfo);
        }
    }

    /// <summary>FeatureDisabled (Low 19): one disabled-feature reply tied to an agent and a transaction.</summary>
    public sealed record SimFeatureDisabled(string ErrorMessage, Guid AgentId, Guid TransactionId)
    {
        public override string ToString()
        {
            return nameof(SimFeatureDisabled);
        }
    }

    public static partial class SimMessages
    {
        internal static bool TryReadEconomyData(ReadOnlySpan<byte> body, out SimEconomyData economy)
        {
            economy = null!;
            var reader = new FieldReader(body);
            if (reader.TryInt32(out var objectCapacity) == false
                || reader.TryInt32(out var objectCount) == false
                || reader.TryInt32(out var priceEnergyUnit) == false
                || reader.TryInt32(out var priceObjectClaim) == false
                || reader.TryInt32(out var pricePublicObjectDecay) == false
                || reader.TryInt32(out var pricePublicObjectDelete) == false
                || reader.TryInt32(out var priceParcelClaim) == false
                || reader.TryFloat32(out var priceParcelClaimFactor) == false
                || reader.TryInt32(out var priceUpload) == false
                || reader.TryInt32(out var priceRentLight) == false
                || reader.TryInt32(out var teleportMinPrice) == false
                || reader.TryFloat32(out var teleportPriceExponent) == false
                || reader.TryFloat32(out var energyEfficiency) == false
                || reader.TryFloat32(out var priceObjectRent) == false
                || reader.TryFloat32(out var priceObjectScaleFactor) == false
                || reader.TryInt32(out var priceParcelRent) == false
                || reader.TryInt32(out var priceGroupCreate) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            economy = new SimEconomyData(
                objectCapacity,
                objectCount,
                priceEnergyUnit,
                priceObjectClaim,
                pricePublicObjectDecay,
                pricePublicObjectDelete,
                priceParcelClaim,
                priceParcelClaimFactor,
                priceUpload,
                priceRentLight,
                teleportMinPrice,
                teleportPriceExponent,
                energyEfficiency,
                priceObjectRent,
                priceObjectScaleFactor,
                priceParcelRent,
                priceGroupCreate);
            return true;
        }

        internal static bool TryReadTelehubInfo(ReadOnlySpan<byte> body, out SimTelehubInfo telehub)
        {
            telehub = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false
                || reader.TryString8(out var objectName) == false
                || reader.TryVector(out var position) == false
                || reader.TryFloat32(out var rotationX) == false
                || reader.TryFloat32(out var rotationY) == false
                || reader.TryFloat32(out var rotationZ) == false
                || reader.TryFloat32(out var rotationW) == false
                || reader.TryBlockCount(out var spawnCount) == false)
            {
                return false;
            }

            var rotation = new Quaternion(rotationX, rotationY, rotationZ, rotationW);

            var spawnPoints = new Vector3[spawnCount];
            for (var index = 0; index < spawnCount; index++)
            {
                if (reader.TryVector(out var spawn) == false)
                {
                    return false;
                }

                spawnPoints[index] = spawn;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            telehub = new SimTelehubInfo(objectId, objectName, position, rotation, Array.AsReadOnly(spawnPoints));
            return true;
        }

        internal static bool TryReadFeatureDisabled(ReadOnlySpan<byte> body, out SimFeatureDisabled disabled)
        {
            disabled = null!;
            var reader = new FieldReader(body);
            if (reader.TryString8(out var errorMessage) == false
                || reader.TryGuid(out var agentId) == false
                || reader.TryGuid(out var transactionId) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            disabled = new SimFeatureDisabled(errorMessage, agentId, transactionId);
            return true;
        }
        /// <summary>
        /// RegionHandleRequest: one region UUID. <c>LLLandmark::requestRegionHandle</c> sends it reliably when a landmark's
        /// region is not known locally, and the reply fills that cache.
        /// </summary>
        internal static byte[] RegionHandleRequest(Guid regionId)
        {
            var body = new byte[GuidSize];
            WriteGuid(body, regionId);
            return body;
        }

        internal static bool TryReadRegionHandleReply(ReadOnlySpan<byte> body, out Guid regionId, out ulong regionHandle)
        {
            regionId = Guid.Empty;
            regionHandle = 0;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readRegion) == false || reader.TryUInt64(out var readHandle) == false)
            {
                return false;
            }

            regionId = readRegion;
            regionHandle = readHandle;
            return true;
        }
    }
}

using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>The region's published economy and upload prices (EconomyData).</summary>
    public sealed record RegionEconomy(int ObjectCapacity, int ObjectCount, int PriceUpload, int PriceGroupCreate,
        int TeleportMinPrice, float TeleportPriceExponent, float EnergyEfficiency, int PriceRentLight,
        float PriceObjectRent, float PriceObjectScaleFactor, int PriceParcelRent, int PriceParcelClaim,
        float PriceParcelClaimFactor, int PriceObjectClaim, int PricePublicObjectDecay, int PricePublicObjectDelete,
        int PriceEnergyUnit);

    /// <summary>The region telehub (TelehubInfo), resolved from the simulator's fallback transform.</summary>
    public sealed record RegionTelehub(Guid ObjectId, string Name, Vector3 Position, Quaternion Rotation,
        IReadOnlyList<Vector3> SpawnPoints);

    /// <summary>Published whenever the region reports its economy values.</summary>
    public sealed record RegionEconomyEvent(RegionEconomy Economy) : ClientEvent;

    /// <summary>Published when the region announces a telehub; a region without one reports a null object id.</summary>
    public sealed record RegionTelehubEvent(RegionTelehub Telehub) : ClientEvent;

    /// <summary>A feature the simulator refused, with the error text and the transaction it belonged to.</summary>
    public sealed record FeatureDisabledEvent(string ErrorMessage, Guid AgentId, Guid TransactionId) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private RegionEconomy? _economy;
        private RegionTelehub? _telehub;

        internal RegionEconomy? Economy => _economy;

        internal RegionTelehub? Telehub => _telehub;

        private void ObserveRegionExtras(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.EconomyData:
                    if (SimMessages.TryReadEconomyData(packet.Body, out var economy) == true)
                    {
                        var converted = Convert(economy);
                        _economy = converted;
                        _events.TryWrite(new RegionEconomyEvent(converted));
                    }

                    break;
                case MessageId.TelehubInfo:
                    if (SimMessages.TryReadTelehubInfo(packet.Body, out var telehub) == true)
                    {
                        // A null object id means the region has no telehub; clearing the cached value is the whole result.
                        _telehub = telehub.ObjectId == Guid.Empty
                            ? null
                            : new RegionTelehub(telehub.ObjectId, telehub.ObjectName, telehub.Position, telehub.Rotation, telehub.SpawnPoints);
                        if (_telehub is not null)
                        {
                            _events.TryWrite(new RegionTelehubEvent(_telehub));
                        }
                    }

                    break;
                case MessageId.FeatureDisabled:
                    if (SimMessages.TryReadFeatureDisabled(packet.Body, out var disabled) == true
                        && disabled.AgentId == login.Agent)
                    {
                        _events.TryWrite(new FeatureDisabledEvent(disabled.ErrorMessage, disabled.AgentId, disabled.TransactionId));
                    }

                    break;
            }
        }

        private static RegionEconomy Convert(SimEconomyData economy)
        {
            return new RegionEconomy(economy.ObjectCapacity, economy.ObjectCount, economy.PriceUpload,
                economy.PriceGroupCreate, economy.TeleportMinPrice, economy.TeleportPriceExponent, economy.EnergyEfficiency,
                economy.PriceRentLight, economy.PriceObjectRent, economy.PriceObjectScaleFactor, economy.PriceParcelRent,
                economy.PriceParcelClaim, economy.PriceParcelClaimFactor, economy.PriceObjectClaim,
                economy.PricePublicObjectDecay, economy.PricePublicObjectDelete, economy.PriceEnergyUnit);
        }
    }
}
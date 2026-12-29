using System.Numerics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// The agent's current parcel in the form the ground context menu needs: About Land, Buy
        /// This Land and Buy Pass. The menu acts on the parcel the agent stands in, an
        /// approximation of LLToolPie::selectParcelAt at the clicked point (the client resolves
        /// parcels by bounds request, not from a local grid).
        /// </summary>
        public readonly record struct LandInteractionState(
            int ParcelLocalId,
            string ParcelName,
            bool ForSale,
            int SalePrice,
            bool UsesPassList,
            int PassPrice,
            bool OwnedBySelf,
            bool IsGroupOwned,
            bool CanBuild);

        public LandInteractionState ResolveLandInteraction()
        {
            return ResolveLandInteraction(CurrentParcel);
        }

        /// <summary>
        /// Resolves the parcel under a ground right-click, matching LLToolPie::selectParcelAt at the
        /// clicked point instead of always using the parcel the agent stands in. The bounds request
        /// is only made for ground picks; failures fall back to the current parcel.
        /// </summary>
        public async Task<LandInteractionState> ResolveLandInteractionAtAsync(
            Vector3 regionLocalPosition,
            CancellationToken cancellationToken = default)
        {
            var client = _session.Client;
            if (client is null)
            {
                return ResolveLandInteraction();
            }

            try
            {
                var parcel = await client.Parcels.GetParcelAtAsync(regionLocalPosition, cancellationToken)
                    .ConfigureAwait(true);
                return ResolveLandInteraction(parcel);
            }
            catch (Exception exception) when (exception is GridException or OperationCanceledException
                or TimeoutException or InvalidOperationException)
            {
                return ResolveLandInteraction();
            }
        }

        private LandInteractionState ResolveLandInteraction(SimParcelProperties? parcel)
        {
            if (parcel is null || parcel.LocalId <= 0)
            {
                return default;
            }

            var selfId = _selfId != Guid.Empty ? _selfId : _session.SelfId;
            var ownedBySelf = parcel.OwnerId != Guid.Empty && parcel.OwnerId == selfId;
            // LLViewerParcelMgr::allowAgentBuild: owners always build; group land builds for members
            // (a cached membership is the closest local signal); otherwise the parcel create flag.
            var groupMember = parcel.IsGroupOwned
                && parcel.GroupId != Guid.Empty
                && _groupMap.ContainsKey(parcel.GroupId);
            var canBuild = ownedBySelf || groupMember || parcel.AllowsCreateObjects;
            return new LandInteractionState(
                parcel.LocalId,
                parcel.Name ?? string.Empty,
                parcel.ForSale,
                parcel.SalePrice,
                parcel.UsesPassList,
                parcel.PassPrice,
                ownedBySelf,
                parcel.IsGroupOwned,
                canBuild);
        }

        /// <summary>
        /// Buys the parcel the agent is standing on (ParcelBuy) after an explicit confirmation,
        /// mirroring the Buy Land button's gates; the simulator charges the price.
        /// </summary>
        public async Task BuyCurrentParcelAsync()
        {
            var client = _session.Client;
            var parcel = CurrentParcel;
            if (client is null
                || parcel is null
                || parcel.LocalId <= 0
                || parcel.ForSale == false
                || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                "Buy this land",
                $"Buy \"{parcel.Name}\" for L${parcel.SalePrice:N0}? This spends L$ from your balance.")
                .ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Parcels
                    .BuyParcelAsync(parcel.LocalId, cancellationToken: _sessionLifetime.Token)
                    .ConfigureAwait(true);
                AddSystemMessage($"Purchase requested for the parcel \"{parcel.Name}\".", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// Buys a temporary access pass for the current parcel (ParcelBuyPass) after confirmation;
        /// requires the parcel's use-pass-list flag and a pass price.
        /// </summary>
        public async Task BuyCurrentParcelPassAsync()
        {
            var client = _session.Client;
            var parcel = CurrentParcel;
            if (client is null
                || parcel is null
                || parcel.LocalId <= 0
                || parcel.UsesPassList == false
                || parcel.PassPrice <= 0
                || ConfirmAsync is null)
            {
                return;
            }

            var confirmed = await ConfirmAsync(
                "Buy a parcel pass",
                $"Buy a pass for \"{parcel.Name}\" for L${parcel.PassPrice:N0}? This spends L$ from your balance.")
                .ConfigureAwait(true);
            if (confirmed == false)
            {
                return;
            }

            try
            {
                await client.Parcels
                    .BuyPassAsync(parcel.LocalId, cancellationToken: _sessionLifetime.Token)
                    .ConfigureAwait(true);
                AddSystemMessage($"A pass for the parcel \"{parcel.Name}\" was requested.", ChatMessageKind.Notice);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }
    }
}

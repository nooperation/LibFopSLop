using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the pay window asks for.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Payments over this many L$ are confirmed; <see cref="PayChoices.NeverConfirm"/> for none.</summary>
        public int PayConfirmAbove => _settings.PayConfirmAbove;

        /// <summary>Who gets the money, as the user may know them; empty when the object does not tell.</summary>
        public async Task<string> FindObjectOwnerNameAsync(Guid objectId, CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                return string.Empty;
            }

            try
            {
                var properties = await client.Objects.GetPropertiesAsync(objectId, token).ConfigureAwait(true);
                if (properties.OwnerId != Guid.Empty)
                {
                    var resident = await client.Names.ResolveAgentNameAsync(properties.OwnerId, token).ConfigureAwait(true);
                    return DisplayNameFor(properties.OwnerId, resident.FullName);
                }

                return properties.GroupId == Guid.Empty
                    ? string.Empty
                    : $"the group {(await client.Names.ResolveGroupNameAsync(properties.GroupId, token).ConfigureAwait(true)).Name}";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("pay-price", "The owner is not known.", new { objectId, error = exception.Message });
                return string.Empty;
            }
        }

        /// <summary>What a buyer gets of an object's contents; null when they cannot be read.</summary>
        public async Task<IReadOnlyList<BuyContent>?> FindBuyContentsAsync(Guid objectId, CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                return null;
            }

            try
            {
                var inventory = await client.Objects.GetVisibleInventoryAsync(objectId, token).ConfigureAwait(true);
                return BuyRules.Contents(inventory.Items);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("buy", "The contents could not be read.", new { objectId, error = exception.Message });
                return null;
            }
        }

        /// <summary>The prices that the object's script set with llSetPayPrice.</summary>
        public async Task<PayChoices> GetPayChoicesAsync(Guid objectId, CancellationToken token)
        {
            if (_session.Client is not { } client)
            {
                return PayChoices.Unknown;
            }

            try
            {
                var price = await client.Objects.GetPayPriceAsync(objectId, token).ConfigureAwait(true);
                DiagnosticsHub.Record("pay-price", "The object told its prices.", new { objectId, price.DefaultPayPrice, price.PayButtons });
                return PayChoices.FromObject(price);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                DiagnosticsHub.Record("pay-price", "No answer about the prices.", new { objectId, error = exception.Message });
                return PayChoices.Unknown;
            }
        }
    }
}

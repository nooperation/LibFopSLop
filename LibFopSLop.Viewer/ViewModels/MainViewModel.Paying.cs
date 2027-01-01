using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the pay window asks for.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>
        /// What the region said last. It refuses a sale with an alert that names the object, such as "Sale of (name) cancelled. Price
        /// does not match expected.", and sends no reply about money then.
        /// </summary>
        private (string Text, long At) _lastAlert = (string.Empty, 0);

        private bool HasRegionNamed(string objectName, long since) =>
            objectName.Length > 0 && _lastAlert.At > since && _lastAlert.Text.Contains(objectName, StringComparison.Ordinal);

        /// <summary>Payments over this many L$ are confirmed; <see cref="PayChoices.NeverConfirm"/> for none.</summary>
        public int PayConfirmAbove => _settings.PayConfirmAbove;

        /// <summary>
        /// A resident's name as the lists of people show it, also of one who is neither a friend nor near. A name that a
        /// restriction hides stays hidden.
        /// </summary>
        private async Task<string> ShownNameAsync(SecondLifeClient client, Guid agentId, CancellationToken token)
        {
            var legacy = (await client.Names.ResolveAgentNameAsync(agentId, token).ConfigureAwait(true)).FullName;
            var known = DisplayNameFor(agentId, legacy);
            if (known != legacy || RlvHidesName(agentId))
            {
                return known;
            }

            try
            {
                return (await ResolveResidentNamesAsync([agentId], token).ConfigureAwait(true)).GetValueOrDefault(agentId, legacy);
            }
            catch (OperationCanceledException)
            {
                return legacy;
            }
        }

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
                    return await ShownNameAsync(client, properties.OwnerId, token).ConfigureAwait(true);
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

        /// <summary>
        /// What an object tells of itself, for the menu of a finger: nothing was under a mouse before, so it may not be known yet.
        /// Null when it does not answer in time.
        /// </summary>
        public async Task<ObjectSaleInfo?> LookAtObjectAsync(Guid objectId, TimeSpan patience)
        {
            if (_session.Client is not { } client)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionLifetime.Token);
            timeout.CancelAfter(patience);
            try
            {
                return await ReadSaleAsync(client, objectId, timeout.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return null;
            }
        }

        /// <summary>The whole object is sold, whichever of its parts was pointed at: its root has the price, as it has the name.</summary>
        private static async Task<ObjectSaleInfo> ReadSaleAsync(SecondLifeClient client, Guid objectId, CancellationToken token)
        {
            var properties = await client.Objects.GetPropertiesAsync(RootIdOf(client, objectId), token).ConfigureAwait(true);
            var type = Enum.IsDefined(typeof(ObjectSaleType), properties.SaleType) ? (ObjectSaleType)properties.SaleType : ObjectSaleType.NotForSale;
            return new ObjectSaleInfo(type, properties.SalePrice, properties.Name, properties.NextOwnerMask);
        }

        private static Guid RootIdOf(SecondLifeClient client, Guid objectId)
        {
            var observed = client.Objects.GetObserved();
            return observed.FirstOrDefault(candidate => candidate.Id == objectId) is { } part ? ResolveObservedRoot(part, observed).Id : objectId;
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
                var inventory = await client.Objects.GetVisibleInventoryAsync(RootIdOf(client, objectId), token).ConfigureAwait(true);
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

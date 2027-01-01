using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// A box that takes money at fixed prices and is for sale, to look at the pay and buy windows. Nobody has to pay: its price
    /// is L$0 at first. Only where rezzing and scripts are allowed (Sandbox Island).
    /// </summary>
    internal sealed class GuiPeerShop(SecondLifeClient client)
    {
        private const string Source = """
            default
            {
                state_entry() { llSetPayPrice(PAY_HIDE, [5, 10, 25, 1000]); }
                money(key giver, integer amount) { }
            }
            """;

        private Guid _box;
        private Guid _script;

        public async Task<Guid> OpenAsync(CancellationToken token)
        {
            if (_box != Guid.Empty)
            {
                return _box;
            }

            var location = client.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var position = location.Position + new Vector3(3, 0, 0);
            var box = await client.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
            {
                Scale = Vector3.One,
                Placement = ObjectPlacement.Raycast,
                RayStart = position + new Vector3(0, 0, 3),
            }, token);
            _box = box.Id;
            await client.Objects.SetNameAsync(_box, "LibFopSLop shop", token);
            var folder = client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(static candidate => candidate.PreferredType == 10) ?? throw new LiveCheckException("ScriptsFolderMissing");
            _script = (await client.Inventory.CreateScriptAsync(folder.Id, "Shop " + Guid.NewGuid().ToString("N")[..6], "Pay window fixture.", token)).Id;
            if ((await client.Inventory.UploadScriptAsync(_script, Source, token)).Compiled != true)
            {
                throw new LiveCheckException("ShopCompileFailed");
            }

            await client.Objects.InsertScriptAsync(_box, _script, running: true, token);
            // A second part: only the first one of an object knows the price
            var lid = await client.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
            {
                Scale = new Vector3(0.5f, 0.5f, 1f),
                Placement = ObjectPlacement.Raycast,
                RayStart = position + new Vector3(0, 0, 3),
            }, token);
            try
            {
                await client.Objects.LinkAsync(_box, [lid.Id], token);
            }
            catch (ObjectException)
            {
                await client.Objects.DeleteAsync(lid.Id, token);
                throw;
            }

            await SetPriceAsync(0, token);
            return _box;
        }

        public Task SetPriceAsync(int price, CancellationToken token) => client.Objects.SetSaleInfoAsync(_box, new ObjectSale(ObjectSaleType.Copy, price), token);

        public async Task CloseAsync()
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            if (_box != Guid.Empty)
            {
                await client.Objects.DeleteAsync(_box, cleanup.Token);
                _box = Guid.Empty;
            }

            if (_script != Guid.Empty)
            {
                await client.Inventory.TrashItemAsync(_script, cleanup.Token);
                await client.Inventory.DeleteTrashedItemAsync(_script, cleanup.Token);
                _script = Guid.Empty;
            }
        }
    }
}

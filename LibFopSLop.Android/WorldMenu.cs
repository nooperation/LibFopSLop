using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>What can be done with what a finger was held on.</summary>
internal static class WorldMenu
{
    public static PhoneCard? For(MainViewModel viewModel, WorldView world, WorldViewport.WorldObjectContextRequest request, PersonPages pages, MainViewModel.ObjectSaleInfo? told = null)
    {
        var choices = new List<CardChoice>();
        var title = "Here";
        CardChoice? block = null;
        if (request.IsAvatar && request.ObjectId == viewModel.SelfId)
        {
            title = viewModel.SelfName;
            var touched = request.AttachmentObjectId;
            if (touched != Guid.Empty)
            {
                choices.Add(Do("Touch what you wear", PhoneIcons.Touch, () => viewModel.TouchObjectAsync(touched, viewModel.ResolveObjectDisplayName(touched), announce: false)));
            }

            choices.Add(new CardChoice(viewModel.SitStandText, () => viewModel.SitStandCommand.Execute(null)) { Icon = viewModel.IsSeated ? PhoneIcons.Stand : PhoneIcons.Sit });
            choices.Add(new CardChoice(viewModel.IsFlying ? "Stop flying" : "Fly", () => viewModel.FlyCommand.Execute(null)) { Icon = viewModel.IsFlying ? PhoneIcons.Land : PhoneIcons.Fly });
        }
        else if (request.IsAvatar)
        {
            var id = request.ObjectId;
            return PersonMenu.For(viewModel, id, viewModel.DisplayNameFor(id, "Resident"), pages, more: Look(world, request));
        }
        else if (request.ObjectId != Guid.Empty)
        {
            var id = request.ObjectId;
            var known = viewModel.ResolveObjectDisplayName(id);
            var name = title = string.IsNullOrWhiteSpace(known) ? told?.Name ?? string.Empty : known;
            var state = viewModel.ResolveObjectInteraction(id);
            if (state.HandlesTouch)
            {
                choices.Add(Do("Touch", PhoneIcons.Touch, () => viewModel.TouchObjectAsync(id, name, WorldLayer.SurfaceOf(request.Surface))));
            }

            if (state.IsSeatedOnSelection)
            {
                choices.Add(new CardChoice("Stand up", () => viewModel.StandCommand.Execute(null)) { Icon = PhoneIcons.Stand });
            }
            else
            {
                choices.Add(Do("Sit here", PhoneIcons.Sit, () => viewModel.SitOnObjectAsync(id, name)));
            }

            var spoken = string.IsNullOrWhiteSpace(name) ? "this object" : name;
            if (state.TakesMoney)
            {
                choices.Add(new CardChoice("Pay", () => viewModel.RequestPayAsync(id, spoken, isObject: true)) { Icon = PhoneIcons.Money });
            }

            if (told is { SaleType: not ObjectSaleType.NotForSale } sale)
            {
                choices.Add(new CardChoice(sale.SalePrice == 0 ? "Get it for free" : $"Buy for L${sale.SalePrice:N0}", () => viewModel.RequestBuyAsync(id, spoken)) { Icon = PhoneIcons.Cart });
            }

            choices.Add(Look(world, request));
            block = state.IsMuted
                ? Do("Unblock", PhoneIcons.Block, () => viewModel.UnmuteObjectAsync(id, name))
                : Do("Block", PhoneIcons.Block, () => BlockAsync(viewModel, id, name)) with { IsGrave = true };
        }

        if (request.FocusPosition is { } position && request.IsAvatar == false)
        {
            choices.Add(Do("Walk here", PhoneIcons.Walk, () => viewModel.WalkToWorldPointAsync(position)));
            choices.Add(Do("Teleport here", PhoneIcons.Place, () => viewModel.TeleportToWorldPointAsync(position)));
        }

        if (block is not null)
        {
            choices.Add(block);
        }

        if (choices.Count == 0)
        {
            return null;
        }

        return new PhoneCard(nameof(WorldMenu), string.IsNullOrWhiteSpace(title) ? "Object" : title, string.Empty, choices) { IsMenu = true };
    }

    private static async Task BlockAsync(MainViewModel viewModel, Guid id, string name)
    {
        if (viewModel.ConfirmAsync is { } ask && await ask("Block object", $"Block {name}? You will no longer hear or read what it says and asks.").ConfigureAwait(true))
        {
            await viewModel.MuteObjectAsync(id, name).ConfigureAwait(true);
        }
    }

    private static CardChoice Do(string label, global::Avalonia.Media.Geometry icon, Func<Task> work) => new(label, () => _ = work()) { Icon = icon };

    /// <summary>The camera goes there until the avatar moves.</summary>
    private static CardChoice Look(WorldView world, WorldViewport.WorldObjectContextRequest request) =>
        new("Look at it", () => world.FrameObjectAt(request.ObjectId, request.FocusPosition ?? default)) { Icon = PhoneIcons.Eye };
}

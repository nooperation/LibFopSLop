using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>Where the menu of a person is opened: what is on the screen already is not offered again.</summary>
internal enum PersonMenuPlace
{
    Elsewhere,
    Chat,
    Profile,
}

/// <summary>What can be done with a resident, the same wherever one is tapped.</summary>
internal static class PersonMenu
{
    /// <summary>Of the picture at the top of a page.</summary>
    public const double HeadSize = 96;

    public static PhoneCard For(MainViewModel viewModel, Guid id, string name, PersonPages pages, string detail = "", PersonMenuPlace place = PersonMenuPlace.Elsewhere, params CardChoice[] more)
    {
        var tiles = new List<CardChoice>();
        var rows = new List<CardChoice>(more);
        if (place == PersonMenuPlace.Elsewhere)
        {
            tiles.Add(new CardChoice("Message", () => pages.OpenChat(id, name)) { Icon = PhoneIcons.Chat });
        }

        if (place != PersonMenuPlace.Profile)
        {
            rows.Insert(0, ProfileOf(id, name, pages));
        }

        // Four fit in a row
        var canCall = pages.Voice is { IsOn: true, IsInCall: false };
        if (canCall)
        {
            tiles.Add(new CardChoice("Call", () => _ = pages.Voice.CallAsync(id, name)) { Icon = PhoneIcons.Phone });
        }

        if (pages.Voice.Others.Any(person => person.AgentId == id))
        {
            rows.Insert(0, new CardChoice("Their voice", () => pages.OpenVoiceOf(id, name)) { Icon = PhoneIcons.Loud });
        }

        if (viewModel.IsFriendOnline(id) && viewModel.FriendSharesMap(id))
        {
            rows.Add(new CardChoice("Show on the map", () => pages.ShowOnMap(id, name)) { Icon = PhoneIcons.Map });
        }

        tiles.Add(new CardChoice("Offer a teleport", () => _ = viewModel.OfferTeleportToAsync(id, name)) { Icon = PhoneIcons.Place });
        tiles.Add(new CardChoice("Ask to join them", () => _ = viewModel.RequestTeleportFromAsync(id, name)) { Icon = PhoneIcons.Walk });
        if (viewModel.IsFriend(id) == false)
        {
            var add = new CardChoice("Add friend", () => _ = viewModel.OfferFriendshipAsync(id, name)) { Icon = PhoneIcons.AddPerson };
            if (tiles.Count < 4)
            {
                tiles.Add(add);
            }
            else
            {
                rows.Add(add);
            }
        }

        rows.Add(new CardChoice("Give something", () => pages.Give(id, name)) { Icon = PhoneIcons.Gift });
        rows.Add(new CardChoice("Pay", () => viewModel.RequestPayAsync(id, name)) { Icon = PhoneIcons.Money });
        // The view model asks before it does either
        if (viewModel.IsFriend(id))
        {
            rows.Add(new CardChoice("Remove friend", () => _ = viewModel.RemoveFriendAsync(id, name)) { Icon = PhoneIcons.RemovePerson, IsGrave = true });
        }

        rows.Add(new CardChoice("Block", () => _ = viewModel.BlockResidentAsync(id, name)) { Icon = PhoneIcons.Block, IsGrave = true });
        return new PhoneCard(nameof(PersonMenu), name, detail, rows) { IsMenu = true, Tiles = tiles };
    }

    public static CardChoice ProfileOf(Guid id, string name, PersonPages pages) => new("Profile", () => pages.OpenProfile(id, name)) { Icon = PhoneIcons.Person };

    /// <summary>The large picture of a page, which opens to be looked at when there is one.</summary>
    public static Control HeadPicture(string name, Bitmap? picture, Action open)
    {
        var round = Picture(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", PhoneStyle.Accent, picture, HeadSize);
        if (picture is null)
        {
            return round;
        }

        var button = new Button
        {
            Content = round,
            Padding = default,
            BorderThickness = default,
            Background = Brushes.Transparent,
            CornerRadius = round.CornerRadius,
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => open();
        AutomationProperties.SetName(button, $"Look at the picture of {name}");
        return button;
    }

    /// <summary>The round picture of a person or a chat, or the first letter of the name while there is none.</summary>
    public static Border Picture(string initial, IBrush brush, Bitmap? picture, double size = 40)
    {
        var letter = PhoneStyle.Text(initial, PhoneStyle.On(brush), size * 0.45 / PhoneStyle.TextScale, isBold: true);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        var round = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = brush,
            Child = letter,
        };
        if (picture is not null)
        {
            Fill(round, picture);
        }

        return round;
    }

    /// <summary>For a picture that comes after its row.</summary>
    public static void Fill(Border round, Bitmap picture)
    {
        round.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        round.Child = null;
    }
}

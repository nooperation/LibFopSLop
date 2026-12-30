using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A long text to read. The places and addresses in it are rows below it, where a thumb can hit them.</summary>
internal static class LinkedText
{
    private const int MostLinks = 20;

    public static void AddTo(StackPanel list, string body, MainViewModel viewModel, PlacePages places)
    {
        var links = SlUrlMatcher.FindAll(body);
        var text = PhoneStyle.Text(MessageParts.Text(body, links, viewModel.ChatLinkNames));
        text.Margin = new Thickness(16, 8);
        list.Children.Add(text);
        var linked = links.Select(static link => LinkedPlace.Of(link.Url)).OfType<LinkedPlace>().Distinct().Take(MostLinks).ToArray();
        if (linked.Length > 0)
        {
            list.Children.Add(PhoneStyle.Heading("Places in the text"));
            foreach (var place in linked)
            {
                list.Children.Add(PhoneStyle.Row(PhoneIcons.Map, place.Text, string.Empty, () => places.ShowOnMap(place)));
            }
        }

        foreach (var address in links.Where(static link => LinkedPlace.Of(link.Url) is null).Select(static link => LinkSafety.ParseWebAddress(link.Url)).OfType<Uri>().Distinct().Take(MostLinks))
        {
            if (viewModel.EvaluateUrl(address, UrlUse.WebLink) != UrlVerdict.Block)
            {
                list.Children.Add(PhoneStyle.Row(PhoneIcons.Open, LinkSafety.TrueAddress(address), "Opens in the browser", () => places.OpenPage(address)));
            }
        }

        list.Children.Add(PhoneStyle.Row(PhoneIcons.Copy, "Copy the text", string.Empty, () => _ = TopLevel.GetTopLevel(list)?.Clipboard?.SetTextAsync(body)));
    }
}

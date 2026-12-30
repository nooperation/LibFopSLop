using Avalonia;
using Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A notecard to read, with the places and things in it as rows below the text. It is written on the desktop.</summary>
internal sealed class NotecardPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly Guid _itemId;
    private readonly ItemPages _items;
    private readonly PlacePages _places;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };

    public NotecardPanel(MainViewModel viewModel, Guid itemId, string name, ItemPages items, PlacePages places, Action close)
    {
        _viewModel = viewModel;
        _itemId = itemId;
        _items = items;
        _places = places;
        Child = PhoneStyle.PageOf(name, close, new PageScroller { Content = _list });
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        Say("Loading…");
        if (_viewModel.Client is not { } client)
        {
            return;
        }

        try
        {
            Fill(await client.Inventory.GetNotecardAsync(_itemId, _viewModel.SessionToken).ConfigureAwait(true));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _list.Children.Clear();
            Say(ErrorText.Describe(exception), isTrouble: true);
            _list.Children.Add(PhoneStyle.Row(PhoneIcons.Note, "Try again", string.Empty, () => _ = LoadAsync()));
        }
    }

    private void Fill(PersonalNotecard notecard)
    {
        _list.Children.Clear();
        var rows = NotecardEmbeddedText.Rows(notecard.Items);
        var body = NotecardEmbeddedText.ToDisplay(notecard.Text, rows).Trim();
        if (body.Length == 0)
        {
            Say("There is nothing written on it.");
        }
        else
        {
            LinkedText.AddTo(_list, body, _viewModel, _places);
        }

        if (rows.Count > 0)
        {
            _list.Children.Add(PhoneStyle.Heading("Things in it"));
            foreach (var row in rows)
            {
                var canOpen = ItemPages.CanOpen(row);
                var line = PhoneStyle.Row(ThingsPanel.IconOf(row.AssetTypeCode), row.Name, canOpen ? row.TypeLabel : $"{row.TypeLabel}, to be taken on a computer", () => _ = _items.OpenAsync(row));
                line.IsEnabled = canOpen;
                _list.Children.Add(line);
            }
        }
    }

    private void Say(string text, bool isTrouble = false)
    {
        var line = PhoneStyle.Text(text, isTrouble ? PhoneStyle.Trouble : PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        _list.Children.Add(line);
    }
}

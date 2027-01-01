using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>A notecard to read, with the places and things in it as rows below the text.</summary>
internal sealed class NotecardPanel : Decorator
{
    private readonly MainViewModel _viewModel;
    private readonly Guid _itemId;
    private readonly string _name;
    private readonly ItemPages _items;
    private readonly PlacePages _places;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };
    private readonly Button _edit;
    private PersonalNotecard? _notecard;
    private NoteWriter? _note;

    public NotecardPanel(MainViewModel viewModel, Guid itemId, string name, ItemPages items, PlacePages places, Action close)
    {
        _viewModel = viewModel;
        _itemId = itemId;
        _items = items;
        _places = places;
        _name = name;
        _edit = PhoneStyle.IconButton(PhoneIcons.Edit, "Change the text", Write);
        _edit.IsVisible = false;
        DockPanel.SetDock(_edit, Dock.Right);
        var title = PhoneStyle.Line(name, size: 20, isBold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(title, 1);
        var head = new DockPanel { HorizontalSpacing = 8 };
        head.Children.Add(_edit);
        head.Children.Add(title);
        Child = PhoneStyle.PageOf(head, close, new PageScroller { Content = _list });
        // Back from writing: there may be something unsaved now, or no longer
        AttachedToVisualTree += (_, _) =>
        {
            if (_notecard is { } notecard)
            {
                Fill(notecard);
            }
        };
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        _edit.IsVisible = false;
        _notecard = null;
        Say("Loading…");
        if (_viewModel.Client is not { } client)
        {
            return;
        }

        try
        {
            _notecard = await client.Inventory.GetNotecardAsync(_itemId, _viewModel.SessionToken).ConfigureAwait(true);
            Fill(_notecard);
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
        var whole = NotecardEmbeddedText.ToDisplay(notecard.Text, rows);
        var body = whole.Trim();
        if (notecard.HasUnparsedEmbeddedItems == false && (_viewModel.InventoryCache.TryGetItem(_itemId, out var item) == false || OwnThings.CanModify(item)))
        {
            _edit.IsVisible = true;
            _note = _viewModel.WriteNote(_itemId, _name, whole, rows);
            if (_note.WasKept)
            {
                _list.Children.Add(PhoneStyle.Row(PhoneIcons.Edit, "Go on writing", "You changed this and have not saved it yet", Write));
            }
        }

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

    private void Write()
    {
        if (_note is { } note)
        {
            _items.Write(note, () => _ = LoadAsync());
        }
    }

    private void Say(string text, bool isTrouble = false)
    {
        var line = PhoneStyle.Text(text, isTrouble ? PhoneStyle.Trouble : PhoneStyle.Quiet);
        line.Margin = new Thickness(16, 8);
        _list.Children.Add(line);
    }
}

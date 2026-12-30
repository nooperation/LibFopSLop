using Avalonia;
using Avalonia.Controls;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>Everybody and everything that is blocked, and the way to take it back.</summary>
internal sealed class BlockedPanel : Decorator
{
    private readonly MutesViewModel _blocked;
    private readonly CardStack _cards;
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, 24) };

    public BlockedPanel(MainViewModel viewModel, CardStack cards, Action close)
    {
        _blocked = new MutesViewModel(viewModel);
        _cards = cards;
        Child = PhoneStyle.PageOf("Blocked", close, new PageScroller { Content = _list });
        AttachedToVisualTree += async (_, _) =>
        {
            Fill();
            await _blocked.LoadAsync().ConfigureAwait(true);
            Fill();
        };
    }

    private void Fill()
    {
        _list.Children.Clear();
        // An object is often blocked more than once: by its name, and each time it was worn anew
        foreach (var entries in _blocked.Entries.GroupBy(static row => row.IsResident ? row.Entry.Id.ToString() : row.Name))
        {
            MuteEntryRow[] rows = [.. entries.OrderByDescending(static entry => entry.Entry.Type == ObjectMuteType.ByName)];
            var row = rows[0];
            _list.Children.Add(PhoneStyle.Row(row.IsResident ? PhoneIcons.Person : PhoneIcons.World, row.Name, DetailsOf(row), () => Ask(rows)));
        }

        var text = _blocked.HasError ? _blocked.ErrorMessage : _blocked.IsBusy ? "Loading…" : _blocked.Entries.Count == 0 ? "Nobody and nothing is blocked." : string.Empty;
        if (text.Length > 0)
        {
            var line = PhoneStyle.Text(text, PhoneStyle.Quiet);
            line.Margin = new Thickness(16);
            _list.Children.Add(line);
        }
    }

    private static string DetailsOf(MuteEntryRow row) => row.Entry.Type == ObjectMuteType.ByName ? "Everything of this name" : row.Details;

    private void Ask(MuteEntryRow[] rows) => _cards.Show(new PhoneCard(rows, rows[0].Name, DetailsOf(rows[0]),
        [new CardChoice("Unblock", () => _ = UnblockAsync(rows)), new CardChoice("Leave blocked", static () => { })]));

    private async Task UnblockAsync(MuteEntryRow[] rows)
    {
        foreach (var row in rows)
        {
            _blocked.SelectedEntry = row;
            await _blocked.RemoveAsync().ConfigureAwait(true);
        }

        Fill();
    }
}

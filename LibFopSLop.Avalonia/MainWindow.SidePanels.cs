using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia;

/// <summary>The panels at the sides: their widths, hiding them, and the choice of buttons under the list of chats.</summary>
public sealed partial class MainWindow
{
    private const double UsualChatsWidth = 270;
    private const double UsualPeopleWidth = 280;
    private double _chatsWidth = UsualChatsWidth;
    private double _peopleWidth = UsualPeopleWidth;

    private void RestoreSidePanels(ViewerSettings settings)
    {
        _chatsWidth = SidePanelWidth(settings.ChatsPanelWidth, UsualChatsWidth, Width);
        _peopleWidth = SidePanelWidth(settings.PeoplePanelWidth, UsualPeopleWidth, Width);
        MainColumns.ColumnDefinitions[0].Width = new GridLength(_chatsWidth);
        MainColumns.ColumnDefinitions[4].Width = new GridLength(_peopleWidth);
        ApplySidePanels();
        ApplySideButtons();
    }

    /// <summary>A remembered width, unless it is none or would leave too little for the middle.</summary>
    internal static double SidePanelWidth(double remembered, double usual, double window)
    {
        const double Narrowest = 150;
        return double.IsFinite(remembered) && remembered >= Narrowest ? Math.Min(remembered, Math.Max(usual, window * 0.4)) : usual;
    }

    private void ApplySidePanels()
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        ShowColumn(0, 1, model.ChatsPanelVisible, ref _chatsWidth);
        ShowColumn(4, 3, model.PeoplePanelVisible, ref _peopleWidth);
        DiagnosticsHub.Record("side-panels", "Side panels.", new { chats = model.ChatsPanelVisible, people = model.PeoplePanelVisible, chatsWidth = _chatsWidth, peopleWidth = _peopleWidth });
    }

    private void ShowColumn(int column, int splitter, bool show, ref double width)
    {
        var columns = MainColumns.ColumnDefinitions;
        if (columns[column].Width.Value > 0)
        {
            width = columns[column].Width.Value;
        }

        columns[column].Width = new GridLength(show ? width : 0);
        columns[splitter].Width = new GridLength(show ? 5 : 0);
    }

    private void RememberSidePanels(ViewerSettings settings)
    {
        var columns = MainColumns.ColumnDefinitions;
        settings.ChatsPanelWidth = Math.Round(columns[0].Width.Value > 0 ? columns[0].Width.Value : _chatsWidth);
        settings.PeoplePanelWidth = Math.Round(columns[4].Width.Value > 0 ? columns[4].Width.Value : _peopleWidth);
    }

    private void ApplySideButtons()
    {
        if (_viewModel?.ShownSideButtons is not { } shown)
        {
            return;
        }

        foreach (var button in SideButtonGrid.Children.OfType<Button>())
        {
            button.IsVisible = button.Tag is string id && shown.Contains(id);
        }
    }

    private void OnSideButtonsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || sender is not Button button)
        {
            return;
        }

        var menu = new ContextMenu();
        var shown = model.ShownSideButtons;
        foreach (var choice in SideButtons.All)
        {
            var item = new MenuItem
            {
                Header = choice.Name,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = shown.Contains(choice.Id),
                StaysOpenOnClick = true,
            };
            item.Click += (_, _) => model.ShowSideButton(choice.Id, item.IsChecked);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("The usual ones", model.ShowUsualSideButtons));
        menu.Open(button);
    }

    private void OnCopyNearbyClick(object? sender, RoutedEventArgs e) => CopyNearbyPeople();

    private void CopyNearbyPeople()
    {
        if (_viewModel is not { FilteredNearbyAvatars.Count: > 0 } model)
        {
            _viewModel?.Announcer.Announce("Nobody is in the list.", AnnouncementPriority.Polite);
            return;
        }

        var text = model.DescribeNearbyPeople();
        DiagnosticsHub.Record("nearby-list", "Copied.", new { people = model.FilteredNearbyAvatars.Count, characters = text.Length });
        _ = CopyToClipboardAsync(text, "Copied the list.");
    }
}

using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia;

/// <summary>The quick switcher, the search through saved chat and the taskbar flash.</summary>
public partial class MainWindow
{
    private const int UnreadBoost = 100;
    private const int OpenConversationBoost = 50;

    private void OnQuickSwitchMenuClick(object? sender, RoutedEventArgs e) => ShowQuickSwitch();

    private void OnChatLogSearchMenuClick(object? sender, RoutedEventArgs e) => ShowChatLogSearch();

    /// <summary>Opens the quick switcher; null when there is no view model.</summary>
    public QuickSwitchWindow? ShowQuickSwitch()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<QuickSwitchWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new QuickSwitchWindow(new QuickSwitchViewModel(BuildQuickSwitchEntries(_viewModel), typed => FindMoreEntries(_viewModel, typed), typed => new QuickSwitchEntry($"Look for “{typed}” in Preferences", "Settings", () => ShowPreferences(typed))));
        window.Show(this);
        return window;
    }

    private IReadOnlyList<QuickSwitchEntry> FindMoreEntries(MainViewModel model, string typed)
    {
        return model.IsConnected && FoundId.FirstIn(typed) is { } id
            ? [new QuickSwitchEntry(typed, "What is this ID?", () => ShowIdLookup(id))]
            : FindInventoryEntries(model, typed);
    }

    private void OnSavedChatsMenuClick(object? sender, RoutedEventArgs e) => ShowSavedChats();

    /// <summary>
    /// Whose saved chats can be read: those of the account that is signed in, and on the sign-in form those of the remembered
    /// accounts, with the one in the form chosen.
    /// </summary>
    private static (IReadOnlyList<SavedChatSource> Sources, SavedChatSource? Chosen) FindSavedChats(MainViewModel model)
    {
        if (model.ShowLogin == false)
        {
            var own = new SavedChatSource(model.Settings.PathAccountName, model.Settings.ResolvedChatLogDirectory);
            return ([own], own);
        }

        var sources = ChatLogLibrary.FindSources(model.Settings);
        return (sources, sources.FirstOrDefault(source => SavedAccount.IsSame(source.Account, model.Login.AccountName)) ?? sources.FirstOrDefault());
    }

    /// <summary>Opens (or focuses) the window to read saved chats in, also before signing in.</summary>
    public SavedChatsWindow? ShowSavedChats()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<SavedChatsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var (sources, chosen) = FindSavedChats(_viewModel);
        var window = new SavedChatsWindow(sources, chosen, _viewModel);
        window.Show(this);
        return window;
    }

    /// <summary>Opens (or focuses) the search through saved chat.</summary>
    public ChatLogSearchWindow? ShowChatLogSearch(string? folder = null)
    {
        if (_viewModel is null)
        {
            return null;
        }

        folder ??= FindSavedChats(_viewModel).Chosen?.Folder ?? string.Empty;
        if (OwnedWindows.OfType<ChatLogSearchWindow>().FirstOrDefault() is { } existing)
        {
            if (existing.Folder == folder)
            {
                existing.Activate();
                return existing;
            }

            existing.Close();
        }

        var window = new ChatLogSearchWindow(folder, canImport: _viewModel.ShowLogin == false);
        window.Show(this);
        return window;
    }

    /// <summary>Opens (or focuses) the window that copies the chats another viewer saved.</summary>
    public ChatLogImportWindow? ShowChatLogImport()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<ChatLogImportWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new ChatLogImportWindow(_viewModel);
        window.Show(this);
        return window;
    }

    private void OnAnimationOverriderMenuClick(object? sender, RoutedEventArgs e) => ShowAnimationOverrider();

    /// <summary>Opens (or focuses) the animation overrider.</summary>
    public AnimationOverriderWindow? ShowAnimationOverrider()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<AnimationOverriderWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new AnimationOverriderWindow(_viewModel);
        window.Show(this);
        return window;
    }

    // The levels may have changed elsewhere, for example with the parcel's music slider
    private void OnVolumeLevelsOpened(object? sender, EventArgs e)
    {
        foreach (var level in _viewModel?.VolumeLevels ?? [])
        {
            level.Notify();
        }
    }

    private void OnVolumeLevelsClosed(object? sender, EventArgs e)
    {
        _viewModel?.SaveVolumeLevels();
    }

    /// <summary>Opens the volume levels, for diagnostics, and returns the popup they are in.</summary>
    public TopLevel? OpenVolumeLevels()
    {
        VolumeLevelsButton.Flyout?.ShowAt(VolumeLevelsButton);
        return TopLevel.GetTopLevel((VolumeLevelsButton.Flyout as Flyout)?.Content as Control);
    }

    private async void OnSaveCameraViewClick(object? sender, RoutedEventArgs e)
    {
        // Measured before the question: the camera goes on moving behind it
        if (_viewModel is not { } viewModel || viewModel.MeasureCameraView() is not { } offsets)
        {
            return;
        }

        var name = await new TextPromptWindow("Save camera view", "Name of the view", viewModel.IsOwnCameraView ? viewModel.Settings.CameraView : string.Empty)
            .ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(name) == false)
        {
            viewModel.SaveCameraView(name, offsets.Eye, offsets.Focus);
        }
    }

    private void OnDeleteCameraViewClick(object? sender, RoutedEventArgs e) => _viewModel?.DeleteCameraView();

    private void OnGridStatusMenuClick(object? sender, RoutedEventArgs e) => ShowGridStatus();

    /// <summary>Opens (or focuses) the grid status; signing in is not needed for it.</summary>
    public void ShowGridStatus()
    {
        if (OwnedWindows.OfType<GridStatusWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new GridStatusWindow().Show(this);
    }

    private void OnVisitorsMenuClick(object? sender, RoutedEventArgs e) => ShowVisitors();

    /// <summary>Opens (or focuses) the list of people who were in the region.</summary>
    public void ShowVisitors()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<VisitorsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new VisitorsWindow(_viewModel).Show(this);
    }

    private void OnRecentPeopleMenuClick(object? sender, RoutedEventArgs e) => ShowRecentPeople();

    /// <summary>Opens (or focuses) the list of people who spoke or were written to.</summary>
    public void ShowRecentPeople()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<RecentPeopleWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new RecentPeopleWindow(_viewModel).Show(this);
    }

    private void OnRegionWatchMenuClick(object? sender, RoutedEventArgs e) => ShowRegionWatch();

    /// <summary>Opens (or focuses) the regions whose going down is reported.</summary>
    public void ShowRegionWatch()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<RegionWatchWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new RegionWatchWindow(_viewModel).Show(this);
    }

    private void OnRestartAnimationsMenuClick(object? sender, RoutedEventArgs e) => _viewModel?.RestartAvatarAnimations();

    private void OnTurnToHeadingClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel && sender is MenuItem { Tag: string degrees })
        {
            RunInBackground(() => viewModel.TurnToHeadingAsync(float.Parse(degrees, System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    private void OnShownPeopleOpened(object? sender, RoutedEventArgs e)
    {
        var shown = _viewModel?.ShownPeople.ToString();
        foreach (var item in ShownPeopleMenu.Items.OfType<MenuItem>())
        {
            item.IsChecked = item.Tag as string == shown;
        }
    }

    private void OnShownPeopleClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel && sender is MenuItem { Tag: string shown })
        {
            viewModel.ShownPeople = Enum.Parse<World.ShownPeople>(shown);
        }
    }

    private void OnPictureGuidesOpened(object? sender, RoutedEventArgs e)
    {
        var guide = _viewModel?.PictureGuide.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "0";
        foreach (var item in PictureGuidesMenu.Items.OfType<MenuItem>())
        {
            item.IsChecked = item.Tag as string == guide;
        }
    }

    private void OnPictureGuideClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel && sender is MenuItem { Tag: string guide })
        {
            viewModel.PictureGuide = int.Parse(guide, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private void OnCameraPathMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<CameraPathWindow>().FirstOrDefault() is { } existing)
        {
            existing.Show();
            existing.Activate();
            return;
        }

        new CameraPathWindow(_viewModel).Show(this);
    }

    private void OnPoseMenuClick(object? sender, RoutedEventArgs e) => ShowPoses();

    /// <summary>Opens (or focuses) the window that poses avatars.</summary>
    public PoseWindow? ShowPoses()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<PoseWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new PoseWindow(_viewModel);
        window.Show(this);
        return window;
    }

    private void OnTurnToNearestMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(viewModel.TurnToNearestPersonAsync);
        }
    }

    private void OnPlayingAnimationsMenuClick(object? sender, RoutedEventArgs e) => ShowPlayingAnimations();

    /// <summary>Opens (or focuses) the list of what plays on the own avatar.</summary>
    public void ShowPlayingAnimations()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<PlayingAnimationsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new PlayingAnimationsWindow(_viewModel).Show(this);
    }

    private void OnGesturesMenuClick(object? sender, RoutedEventArgs e) => ShowGestures();

    /// <summary>Opens (or focuses) the Gestures window.</summary>
    public void ShowGestures()
    {
        if (_viewModel is not { IsConnected: true })
        {
            return;
        }

        if (OwnedWindows.OfType<GesturesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new GesturesWindow(_viewModel).Show(this);
    }

    private void OnOutfitsMenuClick(object? sender, RoutedEventArgs e) => ShowOutfits();

    /// <summary>Opens (or focuses) the saved outfits.</summary>
    public void ShowOutfits()
    {
        if (_viewModel is not { IsConnected: true } || _viewModel.RlvPermits(RlvViewerFeature.Inventory) == false)
        {
            return;
        }

        if (OwnedWindows.OfType<OutfitsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        var window = new OutfitsWindow(_viewModel);
        window.ShowInInventoryRequested += folderId => RunInBackground(() => ShowFolderInInventoryAsync(folderId));
        window.Show(this);
    }

    private void OnSongHistoryMenuClick(object? sender, RoutedEventArgs e) => ShowSongHistory();

    private void OnMusicTitleTapped(object? sender, global::Avalonia.Input.TappedEventArgs e) => ShowSongHistory();

    /// <summary>Opens (or focuses) the songs the parcel music has played.</summary>
    public void ShowSongHistory()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<SongHistoryWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new SongHistoryWindow(_viewModel.Songs).Show(this);
    }

    /// <summary>Opens (or focuses) the values new objects start out with.</summary>
    private void OnNewObjectsMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<NewObjectsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new NewObjectsWindow(_viewModel.Settings).Show(this);
    }

    /// <summary>The menu of a message in the open chat (diagnostics).</summary>
    /// <summary>More than these would not fit on the screen.</summary>
    private const int MaximumFavoriteWear = 40;

    /// <summary>The shortcuts of World, Environment (menu_viewer.xml:946-1003).</summary>
    private static int? EnvironmentOfKey(Key key) => key switch
    {
        Key.X => 0,
        Key.O => 1,
        Key.Y => 2,
        Key.N => 3,
        Key.Z => 4,
        _ => null,
    };

    private void OnEnvironmentMenuOpened(object? sender, RoutedEventArgs e)
    {
        var chosen = _viewModel is { LocalEnvironmentActive: false } viewModel ? viewModel.WorldEnvironmentTime : -1;
        foreach (var item in EnvironmentMenu.Items.OfType<MenuItem>().Where(static item => item.ToggleType == MenuItemToggleType.Radio))
        {
            item.IsChecked = item.Tag is string tag && int.Parse(tag, CultureInfo.InvariantCulture) == chosen;
        }
    }

    private void OnEnvironmentClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag })
        {
            _viewModel?.ChooseEnvironment(int.Parse(tag, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Puts a quote above what is typed in a chat box, and goes on typing there.</summary>
    internal static void PutQuote(TextBox composer, string quote)
    {
        composer.Text = ChatQuote.Before(composer.Text ?? string.Empty, quote);
        composer.CaretIndex = composer.Text.Length;
        composer.Focus();
    }

    internal bool ClickWordInChat(string text, string word) => Transcript.ClickWord(text, word);

    internal IReadOnlyList<string> UseMessageMenu(string text, string choose) => Transcript.UseMessageMenu(text, choose);

    private void OnNotesMenuClick(object? sender, RoutedEventArgs e) => ShowNotes();

    /// <summary>Opens the notes, at one of them when wanted.</summary>
    internal void ShowNotes(Guid? selected = null)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<NotesWindow>().FirstOrDefault() is { } window)
        {
            window.Activate();
        }
        else
        {
            window = new NotesWindow(_viewModel);
            window.Show(this);
        }

        if (selected is { } id)
        {
            window.ShowNote(id);
        }
    }

    private void OnKeptMessagesMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<KeptMessagesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new KeptMessagesWindow(_viewModel).Show(this);
    }

    private void OnMoneyLogMenuClick(object? sender, RoutedEventArgs e) => ShowMoneyLog();

    /// <summary>Opens (or focuses) the list of L$ paid and received.</summary>
    public void ShowMoneyLog()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OwnedWindows.OfType<MoneyLogWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new MoneyLogWindow(_viewModel).Show(this);
    }

    private void OnLandHoldingsMenuClick(object? sender, RoutedEventArgs e) => ShowLandHoldings();

    /// <summary>Opens (or focuses) the list of land the resident owns.</summary>
    public LandHoldingsWindow? ShowLandHoldings()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<LandHoldingsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new LandHoldingsWindow(_viewModel);
        window.Show(this);
        return window;
    }

    private void OnNearbySoundsMenuClick(object? sender, RoutedEventArgs e) => ShowNearbySounds();

    /// <summary>Opens (or focuses) the list of nearby sounds.</summary>
    public NearbySoundsWindow? ShowNearbySounds()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<NearbySoundsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new NearbySoundsWindow(_viewModel);
        window.Show(this);
        return window;
    }

    private void OnHeavyObjectsMenuClick(object? sender, RoutedEventArgs e) => ShowHeavyObjects();

    /// <summary>Opens (or focuses) the list of the objects that cost the most to draw.</summary>
    public HeavyObjectsWindow? ShowHeavyObjects()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<HeavyObjectsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new HeavyObjectsWindow(_viewModel, () => WorldViewport);
        window.Show(this);
        return window;
    }

    private void OnFavoriteWearMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || e.Source != FavoriteWearMenu)
        {
            return;
        }

        FavoriteWearMenu.Items.Clear();
        var worn = model.ListWornItemIds();
        var favorites = model.ListFavoriteWear();
        foreach (var favorite in favorites.Take(MaximumFavoriteWear))
        {
            var isWorn = worn.Contains(favorite.Id);
            // A text block: in a plain header an underscore of the name would become an access key
            var item = new MenuItem { Header = new TextBlock { Text = favorite.Name }, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isWorn };
            AutomationProperties.SetName(item, isWorn ? $"Take off {favorite.Name}" : $"Wear {favorite.Name}");
            item.Click += (_, _) => _ = model.ToggleFavoriteWearAsync(favorite);
            FavoriteWearMenu.Items.Add(item);
        }

        if (favorites.Count == 0)
        {
            FavoriteWearMenu.Items.Add(new MenuItem { Header = "(give clothes or attachments a star in the inventory)", IsEnabled = false });
        }
    }

    private void OnRecentScriptMenusOpened(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || e.Source != RecentScriptMenusMenu)
        {
            return;
        }

        RecentScriptMenusMenu.Items.Clear();
        foreach (var menu in model.RecentScriptMenuList)
        {
            var label = RecentScriptMenus.Describe(menu);
            var item = new MenuItem { Header = new TextBlock { Text = label } };
            AutomationProperties.SetName(item, label);
            item.Click += (_, _) => _ = model.ReopenScriptMenuAsync(menu);
            RecentScriptMenusMenu.Items.Add(item);
        }

        if (RecentScriptMenusMenu.Items.Count == 0)
        {
            RecentScriptMenusMenu.Items.Add(new MenuItem { Header = "(no script has shown you a menu yet)", IsEnabled = false });
        }
    }

    private void OnHiddenObjectsMenuClick(object? sender, RoutedEventArgs e) => ShowHiddenObjects();

    /// <summary>Opens (or focuses) the list of hidden objects.</summary>
    public HiddenObjectsWindow? ShowHiddenObjects()
    {
        if (_viewModel is null)
        {
            return null;
        }

        if (OwnedWindows.OfType<HiddenObjectsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return existing;
        }

        var window = new HiddenObjectsWindow(_viewModel);
        window.Show(this);
        return window;
    }

    private List<QuickSwitchEntry> BuildQuickSwitchEntries(MainViewModel model)
    {
        var entries = new List<QuickSwitchEntry>();
        var people = new HashSet<Guid>();
        var groups = new HashSet<Guid>();
        foreach (var conversation in model.Conversations)
        {
            (conversation.Kind == ConversationKind.Group ? groups : people).Add(conversation.TargetId);
            entries.Add(new QuickSwitchEntry(
                conversation.ShownTitle,
                conversation.HasUnread ? $"{conversation.UnreadCount} unread" : "Open conversation",
                () => ShowConversation(model, conversation),
                conversation.HasUnread ? UnreadBoost : OpenConversationBoost));
        }

        foreach (var friend in model.Friends)
        {
            if (friend.Name.Length > 0 && people.Add(friend.AgentId))
            {
                entries.Add(new QuickSwitchEntry(
                    friend.Name,
                    friend.Online ? "Friend, online" : "Friend",
                    () => ShowPerson(model, friend.AgentId, friend.Name)));
            }
        }

        foreach (var avatar in model.NearbyAvatars)
        {
            // A name @shownames hides must not be found by typing it
            if (avatar.Name.Length > 0 && model.RlvNameFor(avatar.AgentId, avatar.Name) == avatar.Name && people.Add(avatar.AgentId))
            {
                entries.Add(new QuickSwitchEntry(avatar.FormattedName, "Nearby", () => ShowPerson(model, avatar.AgentId, avatar.Name)));
            }
        }

        foreach (var person in model.ListRecentPeople())
        {
            if (people.Add(person.AgentId))
            {
                entries.Add(new QuickSwitchEntry(person.Name, "Recent", () => ShowPerson(model, person.AgentId, person.Name)));
            }
        }

        foreach (var group in model.Groups)
        {
            if (group.Name.Length > 0 && groups.Add(group.GroupId))
            {
                entries.Add(new QuickSwitchEntry(group.Name, "Group chat", () =>
                {
                    CenterTabs.SelectedIndex = 0;
                    _ = model.OpenGroupChatAsync(group);
                }));
            }
        }

        if (model.RlvAllowsTeleportToLandmark)
        {
            foreach (var place in model.FavoritePlaces)
            {
                entries.Add(new QuickSwitchEntry(place.Name, "Teleport to a favourite place", () => TeleportToFavorite(model, place)));
            }
        }

        AddMenuEntries(MainMenu.Items, string.Empty, entries);
        AddWorldViewEntries(entries);
        return entries;
    }

    /// <summary>The settings that lie over the world view and in its options, which no menu has.</summary>
    private void AddWorldViewEntries(List<QuickSwitchEntry> entries)
    {
        if (_worldView is not { } view || WorldViewMenuButton.IsVisible == false)
        {
            return;
        }

        var known = entries.Select(static entry => entry.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        foreach (var control in view.GetLogicalDescendants().OfType<Control>())
        {
            if (control is CheckBox or ComboBox or Slider
                && control.IsEnabled
                && SpokenName(control) is { Length: > 0 } name
                && known.Add(name))
            {
                var isOption = control.GetLogicalAncestors().Contains(WorldViewOptions);
                entries.Add(new QuickSwitchEntry(
                    name,
                    isOption ? "World view options" : "World view",
                    () => GoToWorldViewSetting(control, isOption),
                    OtherNames: CommandWords.For(name)));
            }
        }
    }

    /// <summary>What a screen reader calls a setting: its label, unless it was given a name of its own.</summary>
    private static string? SpokenName(Control control) => AutomationProperties.GetName(control) ?? (control as ContentControl)?.Content as string;

    /// <summary>Goes to a setting without changing it: a box to tick is only marked, a list is opened.</summary>
    private void GoToWorldViewSetting(Control setting, bool isOption)
    {
        CenterTabs.SelectedItem = WorldTab;
        if (isOption)
        {
            WorldViewMenuButton.IsChecked = true;
        }

        DiagnosticsHub.Record("window", "Went to a setting of the world view.", new { name = SpokenName(setting), isOption });
        // It has a place only after the view was laid out
        Dispatcher.UIThread.Post(
            () =>
            {
                setting.BringIntoView();
                setting.Focus(NavigationMethod.Tab);
                if (setting is ComboBox list)
                {
                    list.IsDropDownOpen = true;
                }
            },
            DispatcherPriority.Background);
    }

    private static void TeleportToFavorite(MainViewModel model, FavoritePlace place)
    {
        _ = model.TeleportToLandmarkAsync(place.ItemId, LibFopSLop.Client.InventorySource.Personal, place.Name);
    }

    /// <summary>World > Favourite places: what was read last at once, and the list again when the folder has changed.</summary>
    private async void OnFavoritePlacesMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model || sender is not MenuItem menu || e.Source != menu)
        {
            return;
        }

        var shown = model.FavoritePlaces;
        FillFavoritePlacesMenu(model, menu);
        var hasRead = await model.RefreshFavoritePlacesAsync();
        if (hasRead == false || shown.SequenceEqual(model.FavoritePlaces) == false || shown.Count == 0)
        {
            FillFavoritePlacesMenu(model, menu);
        }
    }

    private static void FillFavoritePlacesMenu(MainViewModel model, MenuItem menu)
    {
        menu.Items.Clear();
        var add = new MenuItem { Header = "_Add this place" };
        add.Click += (_, _) => _ = model.AddFavoritePlaceAsync();
        menu.Items.Add(add);
        menu.Items.Add(new Separator());
        foreach (var place in model.FavoritePlaces)
        {
            // A text block: in a plain header an underscore of the name would become an access key
            var item = new MenuItem { Header = new TextBlock { Text = place.Name }, IsEnabled = model.RlvAllowsTeleportToLandmark };
            AutomationProperties.SetName(item, $"Teleport to {place.Name}");
            ToolTip.SetTip(item, place.Description);
            item.Click += (_, _) => TeleportToFavorite(model, place);
            menu.Items.Add(item);
        }

        if (model.FavoritePlaces.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = model.HasReadFavoritePlaces ? "(no landmarks in your Favorites folder)" : "(loading)", IsEnabled = false });
        }
    }

    private void ShowConversation(MainViewModel model, ConversationViewModel conversation)
    {
        CenterTabs.SelectedIndex = 0;
        model.SelectedConversation = conversation;
        model.FocusComposerCommand.Execute(null);
    }

    private void ShowPerson(MainViewModel model, Guid agentId, string name)
    {
        CenterTabs.SelectedIndex = 0;
        model.OpenDirectMessage(agentId, name, isKnown: true);
        model.FocusComposerCommand.Execute(null);
    }

    private static void AddMenuEntries(ItemCollection items, string menu, List<QuickSwitchEntry> entries)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            var header = (item.Header as string ?? string.Empty).Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('…');
            if (header.Length == 0 || header.StartsWith('('))
            {
                continue;
            }

            if (item.Items.Count > 0)
            {
                AddMenuEntries(item.Items, header, entries);
            }
            else if (item.IsEnabled && item.IsVisible && item.Command?.CanExecute(item.CommandParameter) != false)
            {
                // The item's own click runs its command or handler, and ticks it when it is a toggle
                var kind = item.InputGesture is { } keys ? $"{menu} menu, {keys.ToString("p", null)}" : menu + " menu";
                entries.Add(new QuickSwitchEntry(
                    header,
                    kind,
                    () => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item)),
                    OtherNames: CommandWords.For(header)));
            }
        }
    }

    private void OnAttentionRequested(object? sender, string reason)
    {
        if (ForegroundWindow.IsOfThisProgram() ?? (IsActive || OwnedWindows.Any(window => window.IsActive)))
        {
            return;
        }

        DiagnosticsHub.Record("attention", "Taskbar button flashed.", new { reason, flashed = TaskbarAttention.Flash(this) });
    }
}

using System.Text;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>Small menu commands: sit again, copy the own place, save the inventory list.</summary>
public partial class MainWindow
{
    private static readonly FilePickerFileType s_csvFile = new("CSV file") { Patterns = ["*.csv"] };

    private void OnStationsMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (OwnedWindows.OfType<StationsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new StationsWindow(this, viewModel).Show(this);
    }

    private void OnSitAgainMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.SitAgainAsync() ?? Task.CompletedTask);

    private void OnSitNearestMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.SitOnNearestSeatAsync() ?? Task.CompletedTask);

    private void OnGroupTagPlacesMenuClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestGroupTagPlaces();

    private void OnPlaceSettingsMenuClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestPlaceSettings();

    private void OnPlaceSettingsRequested(object? sender, EventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (OwnedWindows.OfType<PlaceSettingsWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new PlaceSettingsWindow(viewModel).Show(this);
    }

    private void OnAllNoticesMenuClick(object? sender, RoutedEventArgs e) => _viewModel?.RequestAllNotices();

    private void OnAllNoticesRequested(object? sender, EventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (OwnedWindows.OfType<AllNoticesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        new AllNoticesWindow(viewModel).Show(this);
    }

    private void OnGroupTagPlacesRequested(object? sender, EventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (OwnedWindows.OfType<GroupTagPlacesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Refresh();
            existing.Activate();
            return;
        }

        new GroupTagPlacesWindow(viewModel).Show(this);
    }

    private void OnTimerDue(object? sender, TimerReminder timer)
    {
        if (_viewModel is not { } model)
        {
            return;
        }

        ShowOfferToast(new PendingOffer(
            "Timer",
            "Timer",
            timer.Text.Length == 0 ? "The timer has run out" : timer.Text,
            $"It was set for {TimedBlock.UntilText(timer.Due, TrueTime.Now)}.",
            string.Empty,
            choice =>
            {
                if (choice == OfferChoice.Accept)
                {
                    model.Snooze(timer, TimeSpan.FromMinutes(5));
                }

                return Task.CompletedTask;
            })
        {
            AcceptLabel = "5 more minutes",
            DeclineLabel = "Dismiss",
        });
    }

    private void OnRandomOutfitMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.WearRandomOutfitAsync() ?? Task.CompletedTask);

    private void OnUndoOutfitMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.UndoOutfitChangeAsync() ?? Task.CompletedTask);

    private void OnPutBackMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.PutBackAsync() ?? Task.CompletedTask);

    private void OnTouchAgainMenuClick(object? sender, RoutedEventArgs e) => RunInBackground(() => _viewModel?.TouchAgainAsync() ?? Task.CompletedTask);

    private void OnCopyMyLocationMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.DescribeMyLocation() is { } link)
        {
            CopyToClipboard(link, "The link to this place was copied to the clipboard.");
        }
    }

    private void OnAddPickHereMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            RunInBackground(() => viewModel.AddPickAsync(viewModel.PickPlaceHere()));
        }
    }

    private async void OnSaveInventoryListMenuClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the inventory list",
            SuggestedFileName = "inventory.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [s_csvFile],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await SaveInventoryListAsync(path);
        }
    }

    private async void OnSaveFriendListMenuClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save my friends list",
            SuggestedFileName = "friends.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [s_csvFile],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await SaveFriendListAsync(path);
        }
    }

    private async void OnSaveChatMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedConversation is not { } conversation)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save this chat",
            SuggestedFileName = Path.ChangeExtension(ChatLogService.BuildLogPath(string.Empty, conversation.Title, TrueTime.Now.LocalDateTime), "txt"),
            DefaultExtension = "txt",
            FileTypeChoices = [FilePickerFileTypes.TextPlain],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await SaveChatAsync(conversation, path);
        }
    }

    /// <summary>Writes every message that is loaded in the chat, the earlier ones from the log included.</summary>
    internal async Task<int?> SaveChatAsync(ConversationViewModel conversation, string path)
    {
        var messages = conversation.Messages.ToArray();
        try
        {
            await Task.Run(() => File.WriteAllText(path, string.Concat(messages.Select(ChatLogService.FormatLine)), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)));
            _viewModel?.ShowLocalNotice($"Saved {messages.Length:N0} message{(messages.Length == 1 ? string.Empty : "s")}.");
            return messages.Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _viewModel?.ShowLocalNotice($"The chat could not be saved: {exception.Message}");
            return null;
        }
    }

    internal async Task<int?> SaveFriendListAsync(string path)
    {
        if (_viewModel is not { } viewModel)
        {
            return null;
        }

        try
        {
            var lists = viewModel.PeopleListNames;
            var friends = viewModel.Friends
                .Select(friend => new FriendRow(friend.UnlabelledName, friend.AgentId, friend.RightsTo, friend.RightsFrom, [.. lists.Where(name => viewModel.IsOnPeopleList(name, friend.AgentId))]))
                .ToArray();
            await Task.Run(() =>
            {
                using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                FriendListFile.Write(writer, friends);
            });
            viewModel.ShowLocalNotice($"Saved a list of {friends.Length:N0} friend{(friends.Length == 1 ? string.Empty : "s")}.");
            DiagnosticsHub.Record("friend-list", "Friends list saved.", new { friends = friends.Length });
            return friends.Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            viewModel.ShowLocalNotice($"The list could not be saved: {exception.Message}");
            return null;
        }
    }

    internal async Task<(int Items, int UnreadFolders)?> SaveInventoryListAsync(string path)
    {
        if (_viewModel is not { Client: { } client } viewModel || client.Inventory.GetSkeleton() is not { } skeleton)
        {
            return null;
        }

        try
        {
            var cache = viewModel.InventoryCache;
            var result = await Task.Run(() =>
            {
                // With a byte order mark, without which Excel reads the names wrong
                using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                return InventoryListFile.Write(writer, skeleton.Folders, folder => cache.FindFolderItems(folder, InventorySource.Personal, static _ => true));
            });
            viewModel.ShowLocalNotice(
                $"Saved a list of {result.Items:N0} items."
                + (result.UnreadFolders > 0 ? $" {result.UnreadFolders:N0} folders have not been read yet and are missing from it." : string.Empty));
            DiagnosticsHub.Record("inventory-list", "Inventory list saved.", new { items = result.Items, unread = result.UnreadFolders });
            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            viewModel.ShowLocalNotice($"The list could not be saved: {exception.Message}");
            return null;
        }
    }
}

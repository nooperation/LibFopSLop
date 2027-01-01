using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Phone;

/// <summary>Opens what somebody has or was given: a notecard to read, a landmark to go to, a picture to look at.</summary>
internal sealed class ItemPages(MainViewModel viewModel, CardStack cards, PlacePages places, PersonPages people, Action<global::Avalonia.Controls.Control> show, Action close, Action leave, Action<string> tell)
{
    private bool _isOpening;

    /// <summary>By its id alone, as a link in the chat has it.</summary>
    public Task OpenAsync(Guid itemId) => GuardAsync("This item", async client =>
    {
        var details = await client.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, viewModel.SessionToken).ConfigureAwait(true);
        await OpenAsync(client, itemId, details.Item.Name, details.Item.AssetType, details.AssetId, details.Item.Description).ConfigureAwait(true);
    });

    public Task OpenAsync(InventoryItem item) => GuardAsync(item.Name, client => OpenAsync(client, item.Id, item.Name, item.AssetType, item.AssetId, item.Description));

    public Task OpenAsync(InventoryItemOpenRequest request) => GuardAsync(request.Name, client => OpenAsync(client, request.ItemId, request.Name, request.AssetType, request.AssetId, string.Empty));

    /// <summary>What lies in a notecard has no item of its own yet, only its content.</summary>
    public Task OpenAsync(NotecardEmbeddedRow row) => GuardAsync(row.Name, async client =>
    {
        switch (row.OpenAction)
        {
            case NotecardEmbeddedOpen.Texture:
                ShowPicture(row.Name, row.Item.AssetId);
                break;
            case NotecardEmbeddedOpen.Landmark:
                var asset = await client.Inventory.GetAssetAsync(row.Item.AssetId, ViewerAssetType.Landmark, viewModel.SessionToken).ConfigureAwait(true);
                ShowPlace(await LandmarkService.ResolveAssetAsync(client, asset, row.Name, viewModel.SessionToken).ConfigureAwait(true), itemId: null);
                break;
            case NotecardEmbeddedOpen.CallingCard when NotecardEmbeddedText.CallingCardProfileId(row.Item) is var id && id != Guid.Empty:
                people.OpenProfile(id, row.Name);
                break;
        }
    });

    public static bool CanOpen(NotecardEmbeddedRow row) => row.OpenAction is NotecardEmbeddedOpen.Texture or NotecardEmbeddedOpen.Landmark or NotecardEmbeddedOpen.CallingCard;

    /// <param name="saved">Called when there is a new notecard.</param>
    public void WriteNote(Action saved)
    {
        if (viewModel.Client is not null && viewModel.RlvPermits(RlvViewerFeature.Notecard))
        {
            Write(viewModel.WriteNote(), saved);
        }
    }

    public void Write(NoteWriter note, Action saved) => show(new NotePanel(viewModel, note, cards, tell, saved, close));

    /// <summary>What can be done with an item where it lies.</summary>
    /// <param name="changed">Called when it has another name or place.</param>
    public void ShowMenu(InventoryItem item, string about, Action changed)
    {
        if (viewModel.Client?.Inventory.GetSkeleton() is not { } skeleton)
        {
            return;
        }

        var choices = new List<CardChoice> { new("Open", () => _ = OpenAsync(item)) { Icon = ThingsPanel.IconOf(item.AssetType) } };
        if (OwnThings.IsInTrash(skeleton, item.ParentId))
        {
            choices.Add(new CardChoice("Put it back", () => Change(() => viewModel.RestoreItemAsync(item))) { Icon = PhoneIcons.Undo });
            choices.Add(new CardChoice("Delete it for good", () => Change(() => viewModel.DeleteTrashedItemAsync(item))) { Icon = PhoneIcons.Trash, IsGrave = true });
        }
        else
        {
            if (InventoryGifts.CanGive(item))
            {
                choices.Add(new CardChoice("Give to somebody", () => _ = GiveAsync(item)) { Icon = PhoneIcons.Gift });
            }

            if (OwnThings.CanRename(item))
            {
                choices.Add(new CardChoice("Rename", () => AskName(item.Name, name => viewModel.RenameItemAsync(item, name), changed)) { Icon = PhoneIcons.Edit });
            }

            choices.Add(new CardChoice("Move to the Trash", () => Change(() => viewModel.TrashItemAsync(item))) { Icon = PhoneIcons.Trash });
        }

        cards.Show(new PhoneCard(nameof(ShowMenu), item.Name, about, choices) { IsMenu = true });

        void Change(Func<Task<string>> change) => _ = ChangeAsync(item.Name, change, changed);
    }

    public void ShowMenu(InventoryFolder folder, string about, Action changed)
    {
        if (viewModel.Client?.Inventory.GetSkeleton() is not { } skeleton)
        {
            return;
        }

        var choices = new List<CardChoice>();
        if (OwnThings.IsInTrash(skeleton, folder.Id))
        {
            choices.Add(new CardChoice("Put it back", () => Change(() => viewModel.RestoreFolderAsync(folder))) { Icon = PhoneIcons.Undo });
            choices.Add(new CardChoice("Delete it for good", () => Change(() => viewModel.DeleteTrashedFolderAsync(folder))) { Icon = PhoneIcons.Trash, IsGrave = true });
        }
        else
        {
            choices.Add(new CardChoice("Rename", () => AskName(folder.Name, name => viewModel.RenameFolderAsync(folder, name), changed)) { Icon = PhoneIcons.Edit });
            choices.Add(new CardChoice("Move to the Trash", () => Change(() => viewModel.TrashFolderAsync(folder))) { Icon = PhoneIcons.Trash });
        }

        cards.Show(new PhoneCard(nameof(ShowMenu), folder.Name, about, choices) { IsMenu = true });

        void Change(Func<Task<string>> change) => _ = ChangeAsync(folder.Name, change, changed);
    }

    public void EmptyTrash(Action changed) => _ = ChangeAsync("Trash", viewModel.EmptyTrashAsync, changed);

    /// <summary>Not guarded as the others: while somebody is being picked, other things may be opened.</summary>
    private async Task GiveAsync(InventoryItem item)
    {
        try
        {
            if (await viewModel.GiveToSomebodyAsync(item).ConfigureAwait(true) is { Length: > 0 } refusal)
            {
                tell(refusal);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            cards.Show(new PhoneCard(nameof(ItemPages), item.Name, ErrorText.Describe(exception), []) { IsMenu = true });
        }
    }

    private void AskName(string before, Func<string, Task> rename, Action changed)
    {
        var name = PhoneStyle.Box("Name");
        name.Text = before;
        name.MaxLength = InventoryNames.MaximumNameLength;
        // Mostly the whole name is another one
        name.SelectAll();
        cards.Show(new PhoneCard(nameof(AskName), "Rename", string.Empty,
        [
            new CardChoice("Save", () =>
            {
                if (name.Text?.Trim() is not { Length: > 0 } wanted)
                {
                    return false;
                }

                if (wanted != before)
                {
                    _ = ChangeAsync(before, async () =>
                    {
                        await rename(wanted).ConfigureAwait(true);
                        return $"It is called {wanted} now.";
                    }, changed);
                }

                return true;
            }, IsMain: true),
            new CardChoice("Cancel", static () => { }),
        ], Extra: name) { TypeInto = name });
    }

    private Task ChangeAsync(string name, Func<Task<string>> change, Action changed) => GuardAsync(name, async _ =>
    {
        // The grid takes a moment, and a question may come first
        tell("One moment…");
        if (await change().ConfigureAwait(true) is { Length: > 0 } told)
        {
            tell(told);
            viewModel.Announcer.Announce(told, AnnouncementPriority.Polite);
            changed();
        }
    });

    private async Task OpenAsync(SecondLifeClient client, Guid itemId, string name, int? assetType, Guid? assetId, string description)
    {
        switch (assetType)
        {
            case OwnThings.Notecard:
                if (viewModel.RlvPermits(RlvViewerFeature.Notecard))
                {
                    show(new NotecardPanel(viewModel, itemId, name, this, places, close));
                }

                break;
            case OwnThings.Landmark:
                ShowPlace(await LandmarkService.ResolveAsync(client, itemId, InventorySource.Personal, name, viewModel.SessionToken).ConfigureAwait(true), itemId);
                break;
            case OwnThings.Texture:
                var picture = assetId is { } known && known != Guid.Empty
                    ? known
                    : (await client.Inventory.FetchItemDetailsAsync(itemId, InventorySource.Personal, viewModel.SessionToken).ConfigureAwait(true)).AssetId;
                ShowPicture(name, picture ?? Guid.Empty);
                break;
            case OwnThings.CallingCard when viewModel.InventoryCache.TryGetItem(itemId, out var card) && card.CreatorId is { } person && person != Guid.Empty:
                people.OpenProfile(person, name);
                break;
            case OwnThings.Gesture:
                ShowGesture(client, itemId, name);
                break;
            default:
                var about = string.Join("\n\n", new[] { InventoryText.AssetKind(assetType, null), OwnThings.DescriptionOf(description), "It can be used in the viewer on a computer." }.Where(static line => line.Length > 0));
                cards.Show(new PhoneCard(nameof(ItemPages), name, about, []) { IsMenu = true });
                break;
            case OwnThings.Clothing or OwnThings.Attachment or OwnThings.BodyPart:
                await ShowWearableAsync(client, itemId, name, assetType.Value, description).ConfigureAwait(true);
                break;
        }
    }

    private void ShowGesture(SecondLifeClient client, Guid itemId, string name)
    {
        var isPlaying = client.Gestures.IsPlaying(itemId);
        var about = client.Gestures.Active.FirstOrDefault(gesture => gesture.ItemId == itemId) is { } gesture ? GestureSummary.Of(gesture.Steps) : GesturesPanel.Unknown;
        cards.Show(new PhoneCard(nameof(ItemPages), name, about,
        [
            new CardChoice(isPlaying ? "Stop" : "Play", () => _ = GuardAsync(name, async _ =>
            {
                tell("One moment…");
                tell(await viewModel.PlayOrStopGestureAsync(itemId, name).ConfigureAwait(true));
            }), isMain: true) { Icon = isPlaying ? PhoneIcons.Stop : PhoneIcons.Play },
        ])
        {
            IsMenu = true,
        });
    }

    private async Task ShowWearableAsync(SecondLifeClient client, Guid itemId, string name, int assetType, string description)
    {
        var outfit = await client.Appearance.FetchCurrentOutfitAsync(viewModel.SessionToken).ConfigureAwait(true);
        var isWorn = outfit.Links.Any(link => link.TargetId == itemId);
        var isBody = assetType == OwnThings.BodyPart;
        var choices = new List<CardChoice>();
        if (isWorn == false)
        {
            choices.Add(new CardChoice(isBody ? "Wear it instead" : "Wear it", () => _ = GuardAsync(name, async wearer =>
            {
                tell("One moment…");
                if (assetType == OwnThings.Attachment)
                {
                    await wearer.Appearance.AttachItemAsync(itemId, AttachmentPoint.Default, add: true, viewModel.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    // Clothes go over what is there; there is only one body of each kind
                    await wearer.Appearance.AddItemAsync(itemId, replace: isBody, viewModel.SessionToken).ConfigureAwait(true);
                }

                Done($"You put on {name}.");
            }), isMain: true) { Icon = PhoneIcons.Hanger });
        }
        else if (isBody == false)
        {
            choices.Add(new CardChoice("Take it off", () => _ = GuardAsync(name, async wearer =>
            {
                tell("One moment…");
                await wearer.Appearance.RemoveItemsAsync([itemId], viewModel.SessionToken).ConfigureAwait(true);
                Done($"You took off {name}.");
            }), isMain: true) { Icon = PhoneIcons.Minus });
        }

        var about = string.Join("\n\n", new[] { InventoryText.AssetKind(assetType, null) + (isWorn ? ", you wear it now" : string.Empty), OwnThings.DescriptionOf(description) }.Where(static line => line.Length > 0));
        cards.Show(new PhoneCard(nameof(ItemPages), name, about, choices) { IsMenu = true });

        // Seen and heard; the grid may take a few seconds
        void Done(string text)
        {
            tell(text);
            viewModel.Announcer.Announce(text, AnnouncementPriority.Polite);
        }
    }

    private void ShowPicture(string name, Guid assetId)
    {
        if (viewModel.RlvPermits(RlvViewerFeature.Texture))
        {
            show(new PicturePanel(viewModel, assetId, name, close));
        }
    }

    private void ShowPlace(LandmarkTarget target, Guid? itemId)
    {
        var place = new LinkedPlace(target.RegionName, new System.Numerics.Vector3(target.LocalX, target.LocalY, target.LocalZ));
        var isShown = target.IsRegionKnown && viewModel.RlvPermits(RlvViewerFeature.LocationDetails);
        var choices = new List<CardChoice>();
        if (itemId is not null || target.IsRegionKnown)
        {
            choices.Add(new CardChoice("Teleport", () =>
            {
                if (itemId is { } landmark)
                {
                    leave();
                    _ = viewModel.TeleportToLandmarkAsync(landmark, InventorySource.Personal, target.Name);
                }
                else
                {
                    places.Go(place);
                }
            }, isMain: true) { Icon = PhoneIcons.Place });
        }

        if (isShown)
        {
            choices.AddRange(places.LookAt(place));
        }

        var where = isShown ? $"In {place.Text}" : target.IsRegionKnown ? "A landmark" : "Its region is not on the map. It may be gone.";
        cards.Show(new PhoneCard(nameof(ItemPages), target.Name, where, choices) { IsMenu = true });
    }

    /// <summary>One at a time, and what goes wrong is told.</summary>
    private async Task GuardAsync(string name, Func<SecondLifeClient, Task> open)
    {
        if (_isOpening || viewModel.Client is not { } client)
        {
            return;
        }

        _isOpening = true;
        try
        {
            await open(client).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            cards.Show(new PhoneCard(nameof(ItemPages), name, ErrorText.Describe(exception), []) { IsMenu = true });
        }
        finally
        {
            _isOpening = false;
        }
    }
}

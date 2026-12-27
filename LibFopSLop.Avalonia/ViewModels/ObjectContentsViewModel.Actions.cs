using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What the contents window does to an object: LLPanelContents' buttons, the item menu and the "openobject" floater's copy.</summary>
    public sealed partial class ObjectContentsViewModel
    {
        private WorldObjectSnapshot? Observed => _owner.Client?.Objects.FindObserved(_objectId);

        /// <summary>permModify, less what an RLV lock on a worn object takes away.</summary>
        public bool CanChange => Observed is { } observed && (observed.Flags & ObjectFlags.CanModify) != 0 && IsLockedByRlv(observed) == false;

        public bool CanCreateLua => _owner.LuaScriptsEnabled;

        public Guid SelfId => _owner.SelfId;

        /// <summary>What came of sharing the object with another program.</summary>
        internal void ReportSharing(string message) => Status = message;

        private bool IsLockedByRlv(WorldObjectSnapshot observed) => observed.AttachmentItemId != Guid.Empty && _owner.RlvAllowsDetaching(_objectId) == false;

        /// <summary>onNewScriptFlyoutCommit (llpanelcontents.cpp:318-346): a running script called "New Script".</summary>
        public Task NewScriptAsync(ScriptLanguage language) => RunAsync("new-script", "Adding a script…", async (client, token) =>
        {
            var made = await client.Objects.CreateScriptAsync(_objectId, "New Script", string.Empty, enabled: true, language, cancellationToken: token).ConfigureAwait(true);
            var problem = await _owner.StartNewScriptAsync(client, made.Details.Item.Id, made.Details.Item.Name, language, _objectId, token).ConfigureAwait(true);
            return ($"Added \"{made.Details.Item.Name}\".{(problem is null ? string.Empty : $" {problem}")}", made.Details.Item.Id);
        });

        /// <summary>onNewNotecardCommit (llpanelcontents.cpp:412-424).</summary>
        public Task NewNotecardAsync() => RunAsync("new-notecard", "Adding a notecard…", async (client, token) =>
        {
            var made = await client.Objects.CreateNotecardAsync(_objectId, "New Notecard", cancellationToken: token).ConfigureAwait(true);
            return ($"Added \"{made.Details.Item.Name}\".", made.Details.Item.Id);
        });

        /// <summary>Puts copies of inventory items into the object; scripts start running, as a drop on the contents does.</summary>
        public Task AddAsync(IReadOnlyList<InventoryItem> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            return RunAsync("add", "Adding to the object…", async (client, token) =>
            {
                var added = 0;
                foreach (var item in items)
                {
                    Status = $"Adding \"{item.Name}\" ({added + 1} of {items.Count})…";
                    if (item.AssetType == 10)
                    {
                        await client.Objects.InsertScriptAsync(_objectId, item.Id, running: true, token).ConfigureAwait(true);
                    }
                    else
                    {
                        await client.Objects.InsertInventoryItemAsync(_objectId, item.Id, token).ConfigureAwait(true);
                    }

                    added++;
                }

                return (added == 1 ? $"Added \"{items[0].Name}\"." : $"Added {added} items.", null);
            });
        }

        public Task RenameAsync(ObjectContentsItemViewModel item, string name)
        {
            ArgumentNullException.ThrowIfNull(item);
            return EditAsync(item, new ObjectInventoryItemEdit { Name = name });
        }

        public Task EditAsync(ObjectContentsItemViewModel item, ObjectInventoryItemEdit edit)
        {
            ArgumentNullException.ThrowIfNull(item);
            return RunAsync("edit", $"Changing \"{item.Name}\"…", async (client, token) =>
            {
                var changed = await client.Objects.UpdateInventoryItemAsync(_objectId, item.ItemId, edit, token).ConfigureAwait(true);
                return ($"Changed \"{changed.Details.Item.Name}\".", item.ItemId);
            });
        }

        /// <summary>removeItem and removeBatch; the official viewer does not ask, though there is no way back.</summary>
        public async Task DeleteAsync(IReadOnlyList<ObjectContentsItemViewModel> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (items.Count == 0 || await AskAsync("Delete from the object", ObjectContentsRules.DeleteQuestion([.. items.Select(static item => item.Name)])).ConfigureAwait(true) == false)
            {
                return;
            }

            await RunAsync("delete", "Deleting…", async (client, token) =>
            {
                foreach (var item in items)
                {
                    Status = $"Deleting \"{item.Name}\"…";
                    await client.Objects.RemoveInventoryItemAsync(_objectId, item.ItemId, token).ConfigureAwait(true);
                }

                return (items.Count == 1 ? $"Deleted \"{items[0].Name}\"." : $"Deleted {items.Count} items.", null);
            }).ConfigureAwait(true);
        }

        /// <summary>
        /// Takes items out of the object: each into the folder of its kind, or all into a new folder named after the object
        /// (LLFloaterOpenObject::moveToInventory, llfloateropenobject.cpp:150-190), or all into the folder they were dropped on.
        /// No-copy items leave the object, after a question.
        /// </summary>
        public async Task TakeAsync(IReadOnlyList<ObjectContentsItemViewModel> items, bool intoNewFolder, Guid intoFolder = default)
        {
            ArgumentNullException.ThrowIfNull(items);
            if (Observed is not { } observed)
            {
                ErrorMessage = "The object is no longer here.";
                return;
            }

            var ownsObject = (observed.Flags & ObjectFlags.OwnedByYou) != 0;
            var plan = items
                .Select(item => (Item: item, Take: ObjectContentsRules.TakeOf(item.Rights, ownsObject, observed.AttachmentItemId != Guid.Empty)))
                .Where(static entry => entry.Take != ContentsTake.Refused)
                .ToArray();
            if (plan.Length == 0)
            {
                // OpenObjectCannotCopy
                ErrorMessage = "There are no items in this object that you are allowed to copy.";
                return;
            }

            string[] moved = [.. plan.Where(static entry => entry.Take == ContentsTake.Move).Select(static entry => entry.Item.Name)];
            if (moved.Length > 0 && IsLockedByRlv(observed))
            {
                ErrorMessage = "The object is locked on you, so its no-copy items stay in it.";
                return;
            }

            if (ObjectContentsRules.MoveQuestion(moved) is { } question && await AskAsync("Move to your inventory", question).ConfigureAwait(true) == false)
            {
                return;
            }

            await RunAsync("take", "Copying to your inventory…", async (client, token) =>
            {
                var skeleton = client.Inventory.GetSkeleton() ?? throw new InvalidOperationException("Your inventory is not loaded yet.");
                var root = skeleton.RootId;
                var newFolder = intoNewFolder
                    ? (await client.Inventory.CreateFolderAsync(root, FolderNameFor(_objectName), token).ConfigureAwait(true)).Id
                    : Guid.Empty;
                var done = 0;
                var failures = new List<string>();
                foreach (var (item, take) in plan)
                {
                    Status = $"Copying \"{item.Name}\" ({done + failures.Count + 1} of {plan.Length})…";
                    var folder = newFolder != Guid.Empty ? newFolder
                        : intoFolder != Guid.Empty ? intoFolder
                        : skeleton.Folders.FirstOrDefault(candidate => candidate.ParentId == root && candidate.PreferredType == item.AssetType)?.Id ?? root;
                    try
                    {
                        _ = take == ContentsTake.Move
                            ? await client.Objects.MoveInventoryItemAsync(_objectId, item.ItemId, folder, token).ConfigureAwait(true)
                            : await client.Objects.CopyInventoryItemAsync(_objectId, item.ItemId, folder, token).ConfigureAwait(true);
                        done++;
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // One item that will not go must not keep the rest
                        failures.Add($"{item.Name}: {ErrorText.Describe(exception)}");
                    }
                }

                if (newFolder != Guid.Empty)
                {
                    // Read once, so that Search finds what is in it before anyone opens it
                    _owner.InventoryCache.Store(await client.Inventory.FetchFolderAsync(newFolder, InventorySource.Personal, token).ConfigureAwait(true), InventorySource.Personal);
                }

                if (failures.Count > 0)
                {
                    throw new InvalidOperationException($"{done} of {plan.Length} arrived in your inventory. {string.Join(" ", failures)}");
                }

                var left = items.Count - plan.Length;
                var folderName = intoNewFolder ? FolderNameFor(_objectName)
                    : skeleton.Folders.FirstOrDefault(folder => intoFolder != Guid.Empty && folder.Id == intoFolder)?.Name ?? string.Empty;
                return ((done == 1 ? $"\"{plan[0].Item.Name}\" is in your inventory" : $"{done} items are in your inventory")
                    + (folderName.Length > 0 ? $", in the folder \"{folderName}\"." : ".")
                    + (left > 0 ? $" {left} could not be copied." : string.Empty), null);
            }).ConfigureAwait(true);
        }

        /// <summary>"Task Play": send_sound_trigger, so people nearby hear it as well.</summary>
        public Task PlayAsync(ObjectContentsItemViewModel item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item.AssetId is not { } sound || item.CanPlay == false
                ? Task.CompletedTask
                : RunAsync("play", $"Playing \"{item.Name}\"…", async (client, token) =>
                {
                    await client.Sounds.TriggerAsync(sound, cancellationToken: token).ConfigureAwait(true);
                    return ($"Played \"{item.Name}\" at your avatar.", item.ItemId);
                });
        }

        internal static string FolderNameFor(string objectName)
        {
            const int Longest = 63;
            var name = string.IsNullOrWhiteSpace(objectName) ? "Object" : objectName.Trim();
            return name.Length > Longest ? name[..Longest].TrimEnd() : name;
        }

        private Task<bool> AskAsync(string title, string question) => ConfirmAsync is { } confirm ? confirm(title, question) : Task.FromResult(false);

        /// <summary>Asked over the contents window; without it nothing is deleted or moved.</summary>
        public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

        /// <summary>Runs one change, reads the contents again and keeps what the change said in the status line.</summary>
        private async Task RunAsync(string action, string busy, Func<SecondLifeClient, CancellationToken, Task<(string Done, Guid? Select)>> work)
        {
            if (IsBusy || _owner.Client is not { } client)
            {
                return;
            }

            var objectId = _objectId;
            string? done = null;
            string? failed = null;
            Guid? select = null;
            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = busy;
            try
            {
                (done, select) = await work(client, _owner.SessionToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (_owner.SessionToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                failed = exception is InvalidOperationException ? exception.Message : ErrorText.Describe(exception);
            }
            finally
            {
                IsBusy = false;
            }

            DiagnosticsHub.Record("object-contents", done ?? failed ?? action, new { action, objectId, ok = failed is null });
            if (objectId != _objectId)
            {
                return;
            }

            await LoadAsync().ConfigureAwait(true);
            if (HasError == false)
            {
                Status = done ?? Status;
                ErrorMessage = failed ?? string.Empty;
                SelectedItem = select is { } id ? Items.FirstOrDefault(item => item.ItemId == id) : null;
            }

            _owner.Announcer.Announce(failed ?? Status, failed is null ? AnnouncementPriority.Polite : AnnouncementPriority.Assertive);
        }
    }
}

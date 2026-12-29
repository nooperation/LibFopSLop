using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A gesture of the user's own in the Gestures window.</summary>
    public sealed class GestureRow(Guid itemId) : ObservableObject
    {
        private string _name = string.Empty;
        private string _trigger = string.Empty;
        private string _keyText = string.Empty;
        private bool _isActive;
        private bool _isPlaying;

        public Guid ItemId { get; } = itemId;

        public string Name
        {
            get => _name;
            set => Set(ref _name, value, nameof(Name));
        }

        /// <summary>The chat word; empty while the gesture's asset has not been read (inactive gestures).</summary>
        public string Trigger
        {
            get => _trigger;
            set => Set(ref _trigger, value, nameof(Trigger));
        }

        public string KeyText
        {
            get => _keyText;
            set => Set(ref _keyText, value, nameof(KeyText));
        }

        public bool IsActive
        {
            get => _isActive;
            set => Set(ref _isActive, value, nameof(IsActive));
        }

        public bool IsPlaying
        {
            get => _isPlaying;
            set => Set(ref _isPlaying, value, nameof(IsPlaying));
        }

        public string ActiveMark => IsActive ? "✓" : string.Empty;

        public string Label => IsPlaying ? $"{Name} (playing)" : Name;

        public string AccessibleName
        {
            get
            {
                var parts = new List<string> { Label, IsActive ? "active" : "not active" };
                if (Trigger.Length > 0)
                {
                    parts.Add($"trigger {Trigger}");
                }

                if (KeyText.Length > 0)
                {
                    parts.Add($"key {KeyText}");
                }

                return string.Join(", ", parts);
            }
        }

        private void Set<T>(ref T field, T value, string property)
        {
            if (SetProperty(ref field, value, property))
            {
                OnPropertyChanged(nameof(ActiveMark));
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>The Gestures window's data and actions (LLFloaterGesture).</summary>
    public sealed partial class MainViewModel
    {
        private const int GestureAssetType = 21;
        private const int GestureFolderType = 21;
        private const int TrashFolderType = 14;

        /// <summary>
        /// The user's gestures outside Trash, wherever they are kept, by name. The official viewer lists only those in the
        /// Gestures folder and the active ones.
        /// </summary>
        public IReadOnlyList<InventoryItem> ListGestureItems()
        {
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return [];
            }

            var folders = skeleton.Folders.ToDictionary(static folder => folder.Id);
            return InventoryCache.FindItems(InventorySource.Personal, static item => item.AssetType == GestureAssetType)
                .Where(item => IsBelow(folders, item.ParentId, static folder => folder.PreferredType == TrashFolderType) == false)
                .OrderBy(static item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }

        /// <summary>Whether the folder, or one above it, passes <paramref name="test"/>.</summary>
        internal static bool IsBelow(IReadOnlyDictionary<Guid, InventoryFolder> folders, Guid folderId, Func<InventoryFolder, bool> test)
        {
            // A damaged tree could go round in a circle
            for (var steps = 0; steps < 100 && folders.TryGetValue(folderId, out var folder); steps++)
            {
                if (test(folder))
                {
                    return true;
                }

                folderId = folder.ParentId;
            }

            return false;
        }

        /// <summary>Reads the Gestures folder and the folders in it, unless the cache has them as they are now.</summary>
        public async Task LoadGestureFoldersAsync()
        {
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return;
            }

            var folders = skeleton.Folders.ToDictionary(static folder => folder.Id);
            foreach (var folder in skeleton.Folders)
            {
                if (IsBelow(folders, folder.Id, static above => above.PreferredType == GestureFolderType)
                    && InventoryCache.IsCurrent(folder, InventorySource.Personal) == false)
                {
                    await ReloadInventoryFolderAsync(client, folder.Id).ConfigureAwait(true);
                }
            }
        }

        private async Task ReloadInventoryFolderAsync(SecondLifeClient client, Guid folderId)
        {
            InventoryCache.Store(await client.Inventory.FetchFolderAsync(folderId, cancellationToken: SessionToken).ConfigureAwait(true), InventorySource.Personal);
        }

        /// <summary>Plays a gesture, or stops it while it plays. An inactive one becomes active first (LLFloaterGesture::onClickPlay).</summary>
        /// <returns>What happened, in words.</returns>
        public async Task<string> PlayOrStopGestureAsync(Guid itemId, string name)
        {
            if (_session.Client is not { } client)
            {
                return "Sign in to Second Life first.";
            }

            if (client.Gestures.Stop(itemId))
            {
                DiagnosticsHub.Record("gesture", "Gesture stopped.", new { itemId, name });
                return $"Stopped {name}.";
            }

            var gesture = client.Gestures.Active.FirstOrDefault(active => active.ItemId == itemId);
            if (gesture is not null)
            {
                StartGesture(gesture);
                return $"Playing {name}.";
            }

            await client.Appearance.SetGestureActiveAsync(itemId, true, SessionToken).ConfigureAwait(true);
            StartGesture(await client.Gestures.LoadActivatedAsync(itemId, SessionToken).ConfigureAwait(true));
            await RefreshGesturesAsync().ConfigureAwait(true);
            return $"Activated and playing {name}.";
        }

        /// <summary>
        /// Makes gestures active, or inactive when all of them are active already (LLFloaterGesture::onActivateBtnClick).
        /// A gesture that shares its trigger or key with a newly active one becomes inactive.
        /// </summary>
        public async Task<string> ToggleGesturesAsync(IReadOnlyList<Guid> itemIds)
        {
            if (_session.Client is not { } client || itemIds.Count == 0)
            {
                return string.Empty;
            }

            var before = client.Gestures.Active.Select(static gesture => gesture.ItemId).ToHashSet();
            var activate = itemIds.All(before.Contains) == false;
            var changed = 0;
            try
            {
                foreach (var itemId in itemIds)
                {
                    if (before.Contains(itemId) == activate)
                    {
                        continue;
                    }

                    await client.Appearance.SetGestureActiveAsync(itemId, activate, SessionToken).ConfigureAwait(true);
                    if (activate)
                    {
                        await client.Gestures.LoadActivatedAsync(itemId, SessionToken).ConfigureAwait(true);
                    }
                    else
                    {
                        client.Gestures.Stop(itemId);
                        client.Gestures.ForgetActive(itemId);
                    }

                    changed++;
                }
            }
            finally
            {
                await RefreshGesturesAsync().ConfigureAwait(true);
                DiagnosticsHub.Record("gesture", "Gestures toggled.", new { activate, changed, asked = itemIds.Count });
            }

            var now = client.Gestures.Active.Select(static gesture => gesture.ItemId).ToHashSet();
            var pushedOut = activate ? before.Count(id => now.Contains(id) == false) : 0;
            var text = $"{(activate ? "Activated" : "Deactivated")} {(changed == 1 ? "1 gesture" : $"{changed} gestures")}.";
            return pushedOut == 0 ? text : $"{text} {(pushedOut == 1 ? "1 other" : $"{pushedOut} others")} with the same trigger or key became inactive.";
        }

        /// <summary>Makes a gesture in the Gestures folder with the user's default permissions.</summary>
        public async Task<InventoryItem?> CreateGestureAsync(string name)
        {
            if (_session.Client is not { } client
                || client.Inventory.GetSkeleton()?.Folders.FirstOrDefault(static folder => folder.PreferredType == GestureFolderType) is not { } folder)
            {
                return null;
            }

            var mask = GetPermissionDefaults(PermissionDefaultsCategory.Gestures).NextOwnerMask;
            var item = await client.Inventory.CreateGestureAsync(folder.Id, name, cancellationToken: SessionToken, nextOwnerMask: mask).ConfigureAwait(true);
            await ApplyCreatedItemDefaultsAsync(client, item, PermissionDefaultsCategory.Gestures).ConfigureAwait(true);
            InventoryCache.RememberItemInFolder(folder.Id, item, InventorySource.Personal);
            await ReloadInventoryFolderAsync(client, folder.Id).ConfigureAwait(true);
            DiagnosticsHub.Record("gesture", "Gesture created.", new { itemId = item.Id, name });
            return item;
        }

        public async Task RenameGestureAsync(Guid itemId, string name)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            await client.Inventory.UpdateItemMetadataAsync(itemId, name, null, SessionToken).ConfigureAwait(true);
            if (InventoryCache.TryGetItem(itemId, out var item))
            {
                InventoryCache.RememberItemInFolder(item.ParentId, item with { Name = name }, InventorySource.Personal);
                await ReloadInventoryFolderAsync(client, item.ParentId).ConfigureAwait(true);
            }

            await ReloadActiveGestureAsync(itemId).ConfigureAwait(true);
            DiagnosticsHub.Record("gesture", "Gesture renamed.", new { itemId, name });
        }

        /// <summary>An active gesture was changed: its new name, trigger, key and steps count from now on.</summary>
        public async Task ReloadActiveGestureAsync(Guid itemId)
        {
            if (_session.Client is { } client && client.Gestures.Active.Any(gesture => gesture.ItemId == itemId))
            {
                client.Gestures.Forget(itemId);
                await client.Gestures.LoadActivatedAsync(itemId, SessionToken).ConfigureAwait(true);
            }
        }

        /// <summary>Moves gestures to Trash, making them inactive first (LLFloaterGesture::onDeleteSelected).</summary>
        /// <returns>What happened, in words.</returns>
        public async Task<string> TrashGesturesAsync(IReadOnlyList<Guid> itemIds)
        {
            if (_session.Client is not { } client || client.Inventory.GetSkeleton() is not { } skeleton)
            {
                return "Sign in to Second Life first.";
            }

            var folders = skeleton.Folders.ToDictionary(static folder => folder.Id);
            var touched = new HashSet<Guid>();
            var kept = 0;
            var moved = 0;
            var deactivated = false;
            try
            {
                foreach (var itemId in itemIds)
                {
                    InventoryCache.TryGetItem(itemId, out var item);
                    if (item is not null && IsBelow(folders, item.ParentId, folder => Settings.ProtectedFolders.Contains(folder.Id)))
                    {
                        kept++;
                        continue;
                    }

                    if (client.Gestures.Active.Any(gesture => gesture.ItemId == itemId))
                    {
                        client.Gestures.Stop(itemId);
                        await client.Appearance.SetGestureActiveAsync(itemId, false, SessionToken).ConfigureAwait(true);
                        client.Gestures.ForgetActive(itemId);
                        deactivated = true;
                    }

                    var trashed = await client.Inventory.TrashItemAsync(itemId, SessionToken).ConfigureAwait(true);
                    InventoryCache.RememberItemInFolder(trashed.ParentId, trashed, InventorySource.Personal);
                    moved++;
                    if (item is not null)
                    {
                        touched.Add(item.ParentId);
                    }
                }
            }
            finally
            {
                foreach (var folderId in touched)
                {
                    await ReloadInventoryFolderAsync(client, folderId).ConfigureAwait(true);
                }

                if (deactivated)
                {
                    await RefreshGesturesAsync().ConfigureAwait(true);
                }

                DiagnosticsHub.Record("gesture", "Gestures moved to Trash.", new { moved, kept });
            }

            var text = $"Moved {(moved == 1 ? "1 gesture" : $"{moved} gestures")} to Trash.";
            return kept == 0 ? text : $"{text} {kept} in protected folders stayed.";
        }

        /// <summary>Brings the window's rows up to date in place, so that selection and scroll position stay.</summary>
        internal void UpdateGestureRow(GestureRow row, InventoryItem? item)
        {
            var gestures = _session.Client?.Gestures;
            var active = gestures?.Active.FirstOrDefault(gesture => gesture.ItemId == row.ItemId);
            row.Name = item?.Name ?? active?.Name ?? row.Name;
            row.IsActive = active is not null;
            row.IsPlaying = gestures?.IsPlaying(row.ItemId) == true;
            if (active is not null)
            {
                row.Trigger = active.Trigger;
                row.KeyText = active.Key is 0 or GestureClient.NoKey ? string.Empty : DescribeGestureKey(active.Key, active.Mask);
            }
        }
    }
}

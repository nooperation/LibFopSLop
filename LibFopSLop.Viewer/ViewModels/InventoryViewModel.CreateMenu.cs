using Avalonia.Threading;
using LibFopSLop.Avalonia.Character;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>What a folder's New menu creates (menu_create_inventory_item, llviewerinventory.cpp:1890-2016).</summary>
    public enum InventoryCreateKind
    {
        Gesture,
        Material,
        Sky,
        Water,
        DayCycle,
        Wearable,
    }

    /// <summary>IV3: the inventory folder menu's create entries and the folder regrouping actions.</summary>
    public sealed partial class InventoryViewModel
    {
        private const string NewFolderName = "New Folder";

        /// <summary>The New Clothes submenu in menu_inventory.xml order, with LLWearableType ids.</summary>
        public static readonly IReadOnlyList<(string Label, int Type)> NewClothingTypes =
        [
            ("Shirt", 4), ("Pants", 5), ("Shoes", 6), ("Socks", 7), ("Jacket", 8), ("Skirt", 12), ("Gloves", 9),
            ("Undershirt", 10), ("Underpants", 11), ("Alpha Mask", 13), ("Tattoo", 14), ("Universal", 16), ("Physics", 15),
        ];

        /// <summary>The New Body Parts submenu.</summary>
        public static readonly IReadOnlyList<(string Label, int Type)> NewBodyPartTypes =
        [
            ("Shape", 0), ("Skin", 1), ("Hair", 2), ("Eyes", 3),
        ];

        /// <summary>
        /// Folders that offer the create entries (LLFolderBridge::buildContextMenu, llinventorybridge.cpp:4596-4660): personal
        /// folders outside Trash, not the Current Outfit folder, and nothing in the My Outfits tree, whose folders only
        /// offer New Outfit / New Outfit Folder.
        /// </summary>
        public static bool IsCreateDestination(InventoryTreeNodeViewModel? folder) =>
            folder is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsInTrash: false, IsTrash: false }
            && folder.PreferredType is not (CurrentOutfitFolderType or SavedOutfitFolderType)
            && IsInMyOutfits(folder) == false;

        /// <summary>New folder also works inside My Outfits (New Outfit Folder) but never in an outfit, COF or Trash.</summary>
        public static bool IsFolderCreateDestination(InventoryTreeNodeViewModel? folder) =>
            folder is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsInTrash: false, IsTrash: false }
            && folder.PreferredType is not (CurrentOutfitFolderType or SavedOutfitFolderType);

        private static bool IsInMyOutfits(InventoryTreeNodeViewModel folder)
        {
            for (var current = folder; current is not null; current = current.ParentFolder)
            {
                if (current.PreferredType == MyOutfitsFolderType)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The official default name for a created item (NEW_GESTURE_NAME, NEW_MATERIAL_NAME, LLWearableType names).</summary>
        public static string DefaultCreateName(InventoryCreateKind kind, int wearableType = -1) => kind switch
        {
            InventoryCreateKind.Gesture => "New Gesture",
            InventoryCreateKind.Material => "New Material",
            InventoryCreateKind.Sky => "New Sky",
            InventoryCreateKind.Water => "New Water",
            InventoryCreateKind.DayCycle => "New Day Cycle",
            _ => SecondLifeWearableTypes.NewName(wearableType),
        };

        /// <summary>
        /// Creates one item in the selected folder (or the selected item's folder) with the official default name offered for
        /// editing first, as the existing New notecard/script do. Gestures open their editor afterwards (create_gesture_cb).
        /// </summary>
        public async Task CreateInSelectedFolderAsync(InventoryCreateKind kind, int wearableType = -1)
        {
            if (_owner.Client is not { } client || SelectedFolderForCreate is not { } folder || IsCreateDestination(folder) == false)
            {
                return;
            }

            var defaultName = DefaultCreateName(kind, wearableType);
            var name = (await PromptAsync($"Create {defaultName[4..].ToLowerInvariant()}", "Name", defaultName).ConfigureAwait(true))?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            try
            {
                var token = _owner.SessionToken;
                InventoryItem item;
                switch (kind)
                {
                    case InventoryCreateKind.Gesture:
                    {
                        var mask = _owner.GetPermissionDefaults(PermissionDefaultsCategory.Gestures).NextOwnerMask;
                        item = await client.Inventory.CreateGestureAsync(folder.Id, name, cancellationToken: token, nextOwnerMask: mask).ConfigureAwait(true);
                        await _owner.ApplyCreatedItemDefaultsAsync(client, item, PermissionDefaultsCategory.Gestures).ConfigureAwait(true);
                        break;
                    }

                    case InventoryCreateKind.Material:
                        item = await client.Inventory.CreateMaterialAsync(folder.Id, name, cancellationToken: token,
                            nextOwnerMask: _owner.GetPermissionDefaults(PermissionDefaultsCategory.Materials).NextOwnerMask).ConfigureAwait(true);
                        await _owner.ApplyCreatedItemDefaultsAsync(client, item, PermissionDefaultsCategory.Materials).ConfigureAwait(true);
                        break;
                    case InventoryCreateKind.Sky or InventoryCreateKind.Water or InventoryCreateKind.DayCycle:
                    {
                        // LLSettingsType: sky 0, water 1, day cycle 2.
                        var settingsType = kind switch { InventoryCreateKind.Sky => (byte)0, InventoryCreateKind.Water => (byte)1, _ => (byte)2 };
                        item = await client.Inventory.CreateSettingsAsync(folder.Id, name, cancellationToken: token, settingsType: settingsType).ConfigureAwait(true);
                        await _owner.ApplyCreatedItemDefaultsAsync(client, item, PermissionDefaultsCategory.Settings).ConfigureAwait(true);
                        break;
                    }

                    default:
                        // LLAgentWearables::createWearable(type, wear=false, parent_id): made, not worn.
                        item = await _owner.CreateUnwornWearableAsync(wearableType, folder.Id, name).ConfigureAwait(true);
                        break;
                }

                _owner.InventoryCache.RememberItemInFolder(folder.Id, item, folder.Source);
                folder.IsExpanded = true;
                folder.AddItems([item], [], ItemPageSize, reset: false);
                ApplyWornMarks(folder);
                ApplyFilter();
                LastCreatedItemId = item.Id;
                Status = $"Created {item.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                if (FindItemNode(folder, item.Id) is { } node)
                {
                    SelectedNodes.Clear();
                    SelectedNode = node;
                    if (kind is InventoryCreateKind.Gesture or InventoryCreateKind.Material)
                    {
                        await OpenSelectedAsync().ConfigureAwait(true);
                    }
                }
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>The item the last create entry made (diagnostics cleanup).</summary>
        public Guid? LastCreatedItemId { get; private set; }

        /// <summary>
        /// "Create folder from selected" (llinventoryfunctions.cpp:3666-3714): every selected row must share one personal
        /// parent outside Trash, and protected folders never move.
        /// </summary>
        public bool CanCreateFolderFromSelection()
        {
            var targets = SelectionTargets();
            if (targets.Count == 0 || targets[0].ParentFolder is not { } parent || IsFolderCreateDestination(parent) == false)
            {
                return false;
            }

            return targets.All(node => node.ParentFolder == parent
                && node.Source == InventorySource.Personal
                && IsKeptInPlace(node) == false
                && (node.IsFolder == false || node.IsFolderLink || IsProtectedFolderType(node.PreferredType) == false));
        }

        /// <summary>
        /// Makes a folder (named in the CreateSubfolder prompt, "New Folder" when blank) beside the selection and moves the
        /// selection into it without restamping (move_items_to_new_subfolder / move_items_to_folder, :2175-2252).
        /// </summary>
        public async Task CreateFolderFromSelectionAsync()
        {
            if (_owner.Client is not { } client || CanCreateFolderFromSelection() == false)
            {
                return;
            }

            var targets = SelectionTargets();
            var parent = targets[0].ParentFolder!;
            var name = (await PromptAsync("Create folder from selected", "Folder name", NewFolderName).ConfigureAwait(true))?.Trim();
            if (name is null)
            {
                return;
            }

            if (name.Length == 0)
            {
                name = NewFolderName;
            }

            try
            {
                var created = await client.Inventory.CreateFolderAsync(parent.Id, name, _owner.SessionToken).ConfigureAwait(true);
                await MoveRowsAsync(client, targets, created.Id).ConfigureAwait(true);
                AddSubfolderIndexed(parent, InventoryTreeNodeViewModel.Folder(
                    this, created.Id, parent.Id, created.Name, InventorySource.Personal, created.PreferredType, parent, created.Version));
                foreach (var folderNode in targets.Where(node => node.IsFolder && node.IsFolderLink == false))
                {
                    RemoveFolderNode(folderNode);
                }

                await ReloadFolderAsync(parent).ConfigureAwait(true);
                if (FindFolder(created.Id) is { } row)
                {
                    row.IsExpanded = true;
                    await LoadFolderAsync(row, refresh: true).ConfigureAwait(true);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    SelectedNodes.Clear();
                    SelectedNode = row;
                }

                Status = $"Moved {targets.Count} item{(targets.Count == 1 ? string.Empty : "s")} into {created.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>
        /// "Ungroup folder items" (llinventorybridge.cpp:4829-4836): a single folder with children, not an outfit and not in
        /// My Outfits.
        /// </summary>
        public static bool CanUngroupFolder(InventoryTreeNodeViewModel? folder) =>
            folder is { IsFolder: true, IsFolderLink: false, Source: InventorySource.Personal, IsRoot: false, IsInTrash: false, IsTrash: false }
            && folder.ParentFolder is not null
            && folder.PreferredType != SavedOutfitFolderType
            && IsKeptInPlace(folder) == false
            && IsProtectedFolderType(folder.PreferredType) == false
            && IsInMyOutfits(folder) == false;

        /// <summary>
        /// Moves the folder's children up to its parent without restamping, then sends the emptied folder to Trash
        /// (ungroup_folder_items, llinventoryfunctions.cpp:2441-2470; LLInventoryModel::removeCategory).
        /// </summary>
        public async Task UngroupSelectedFolderAsync()
        {
            if (_owner.Client is not { } client || SelectedNode is not { } folder || CanUngroupFolder(folder) == false)
            {
                return;
            }

            var parent = folder.ParentFolder!;
            try
            {
                var contents = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, _owner.SessionToken).ConfigureAwait(true);
                if (contents.Folders.Count + contents.Items.Count + contents.Links.Count == 0)
                {
                    Status = $"{folder.Name} is empty.";
                    return;
                }

                var rows = contents.Items.Select(item => item.Id).Concat(contents.Links.Select(link => link.Id)).ToArray();
                for (var start = 0; start < rows.Length; start += byte.MaxValue)
                {
                    var batch = rows.Skip(start).Take(byte.MaxValue).Select(id => new InventoryMovedItem(id, parent.Id, string.Empty)).ToArray();
                    await client.Inventory.MoveItemsAsync(batch, stamp: false, _owner.SessionToken).ConfigureAwait(true);
                }

                foreach (var child in contents.Folders.Where(child => IsProtectedFolderType(child.PreferredType) == false))
                {
                    await client.Inventory.MoveFolderAsync(child.Id, parent.Id, stamp: false, _owner.SessionToken).ConfigureAwait(true);
                }

                if (FindTrashFolder() is { } trash)
                {
                    await client.Inventory.MoveFolderAsync(folder.Id, trash.Id, stamp: true, _owner.SessionToken).ConfigureAwait(true);
                    MoveFolderNode(folder, trash);
                }
                else
                {
                    RemoveFolderNode(folder);
                }

                await ReloadFolderAsync(parent).ConfigureAwait(true);
                SelectedNodes.Clear();
                SelectedNode = parent;
                Status = $"Moved the contents of {folder.Name} into {parent.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Moves item and link rows in UDP batches and folders one by one, never restamping.</summary>
        private async Task MoveRowsAsync(SecondLifeClient client, IReadOnlyList<InventoryTreeNodeViewModel> rows, Guid destination)
        {
            var itemRows = rows.Where(node => node.IsItem)
                .Select(node => node.IsLink || node.IsFolderLink ? node.LinkId : node.TargetId)
                .ToArray();
            for (var start = 0; start < itemRows.Length; start += byte.MaxValue)
            {
                var batch = itemRows.Skip(start).Take(byte.MaxValue).Select(id => new InventoryMovedItem(id, destination, string.Empty)).ToArray();
                await client.Inventory.MoveItemsAsync(batch, stamp: false, _owner.SessionToken).ConfigureAwait(true);
            }

            foreach (var folder in rows.Where(node => node.IsFolder && node.IsFolderLink == false))
            {
                await client.Inventory.MoveFolderAsync(folder.Id, destination, stamp: false, _owner.SessionToken).ConfigureAwait(true);
            }
        }
    }
}

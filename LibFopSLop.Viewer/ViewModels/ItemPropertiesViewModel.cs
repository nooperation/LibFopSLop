using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Editable, human-readable properties for one inventory item.</summary>
    public sealed class ItemPropertiesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly Guid _itemId;
        private readonly InventorySource _source;
        private InventoryItemDetails? _details;
        private string _name = string.Empty;
        private string _note = string.Empty;
        private string _description = string.Empty;
        private string _status = "Loading properties…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _ownerModify;
        private bool _ownerCopy;
        private bool _ownerTransfer;
        private bool _nextModify;
        private bool _nextCopy;
        private bool _nextTransfer;
        private string _creatorName = string.Empty;
        private string _ownerName = string.Empty;

        public ItemPropertiesViewModel(MainViewModel owner, Guid itemId, string name, InventorySource source)
        {
            _owner = owner;
            _itemId = itemId;
            _source = source;
            _name = name;
            _note = owner.ItemNote(itemId) ?? string.Empty;
            IsReadOnly = source != InventorySource.Personal;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave, ReportError);
            CopyToInventoryCommand = new AsyncRelayCommand(CopyToInventoryAsync, () => IsReadOnly && !IsBusy, ReportError);
            ViewCreatorCommand = new RelayCommand(ViewCreator, () => CanViewCreator);
            ViewOwnerCommand = new RelayCommand(ViewOwner, () => CanViewOwner);
        }

        public event EventHandler<string>? Saved;

        public bool IsReadOnly { get; }
        public bool CanEdit => IsReadOnly == false;

        public bool CanSave => CanEdit
            && IsBusy == false
            && _details is not null
            && Name.Trim().Length > 0;

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(CanSave));
                    SaveCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        public bool HasNote => _source == InventorySource.Personal;

        /// <summary>The user's own note, which stays on this computer.</summary>
        public string Note
        {
            get => _note;
            set => SetProperty(ref _note, value ?? string.Empty);
        }

        /// <summary>Called when the window is done with the note; nothing happens when it is as before.</summary>
        public void KeepNote()
        {
            if (HasNote && _owner.SetItemNote(_itemId, Note) is { } problem)
            {
                ErrorMessage = problem;
            }
        }

        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => ErrorMessage.Length > 0;

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanSave));
                    SaveCommand.RaiseCanExecuteChanged();
                    CopyToInventoryCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string ItemIdText => _itemId.ToString("D");
        public string AssetIdText => ShownAssetId.Text(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public bool CanCopyAssetId => ShownAssetId.MayCopy(_details?.AssetId, ShownAssetId.RightsOf(_details, _owner.SelfId), _source == InventorySource.Library);
        public string KindText => _details is null
            ? "Loading…"
            : InventoryText.AssetKind(_details.Item.AssetType, _details.Item.InventoryType);
        public string CreatorText => string.IsNullOrWhiteSpace(_creatorName)
            ? FormatId(_details?.CreatorId)
            : _creatorName;
        public string OwnerText => string.IsNullOrWhiteSpace(_ownerName)
            ? FormatId(_details?.OwnerId)
            : _ownerName;
        public bool CanViewCreator => _details?.CreatorId is { } id && id != Guid.Empty;
        public bool CanViewOwner => _details?.OwnerId is { } id && id != Guid.Empty;
        public string CreatedText => _details?.CreatedAt is { } created ? created.LocalDateTime.ToString("g") : "Not reported";
        public string SaleText => _details?.SaleType switch
        {
            "not" => "Not for sale",
            "orig" => $"Original for L${_details.SalePrice ?? 0}",
            "copy" => $"Copy for L${_details.SalePrice ?? 0}",
            "cntn" => $"Contents for L${_details.SalePrice ?? 0}",
            null => "Not reported",
            var sale => $"{sale} for L${_details.SalePrice ?? 0}",
        };
        public string GroupRightsText => DescribeMask(_details?.GroupMask);
        public string EveryoneRightsText => DescribeMask(_details?.EveryoneMask);
        public string PermissionsSummary => $"You can: {DescribeGrant(_details?.OwnerMask)}. The next owner can: {DescribeGrant(_details?.NextOwnerMask)}.";

        public bool OwnerModify
        {
            get => _ownerModify;
            set => SetProperty(ref _ownerModify, value);
        }

        public bool OwnerCopy
        {
            get => _ownerCopy;
            set => SetProperty(ref _ownerCopy, value);
        }

        public bool OwnerTransfer
        {
            get => _ownerTransfer;
            set => SetProperty(ref _ownerTransfer, value);
        }

        public bool NextModify
        {
            get => _nextModify;
            set => SetProperty(ref _nextModify, value);
        }

        public bool NextCopy
        {
            get => _nextCopy;
            set => SetProperty(ref _nextCopy, value);
        }

        public bool NextTransfer
        {
            get => _nextTransfer;
            set => SetProperty(ref _nextTransfer, value);
        }

        public AsyncRelayCommand SaveCommand { get; }
        public AsyncRelayCommand CopyToInventoryCommand { get; }
        public RelayCommand ViewCreatorCommand { get; }
        public RelayCommand ViewOwnerCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                Status = "Properties unavailable.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading properties…";
            try
            {
                _details = await client.Inventory.FetchItemDetailsAsync(_itemId, _source, _owner.SessionToken).ConfigureAwait(true);
                Name = _details.Item.Name;
                Description = _details.Item.Description;
                ApplyMasks(_details.OwnerMask, _details.NextOwnerMask);
                NotifyDetailsChanged();
                await ResolveCreatorOwnerAsync().ConfigureAwait(true);
                Status = IsReadOnly ? "Library item. Properties are read-only." : "Properties loaded.";
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load item properties.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SaveAsync()
        {
            var client = _owner.Client;
            if (client is null || _details is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving properties…";
            try
            {
                var ownerMask = BuildMask(_details.OwnerMask, OwnerModify, OwnerCopy, OwnerTransfer);
                var nextMask = BuildMask(_details.NextOwnerMask, NextModify, NextCopy, NextTransfer);
                var nameChanged = Name != _details.Item.Name;
                var descriptionChanged = Description != _details.Item.Description;
                var ownerChanged = ownerMask != _details.OwnerMask;
                var nextChanged = nextMask != _details.NextOwnerMask;
                if (nameChanged == false && descriptionChanged == false && ownerChanged == false && nextChanged == false)
                {
                    Status = "No changes to save.";
                    return;
                }

                _details = await client.Inventory.UpdateItemPropertiesAsync(
                    _itemId,
                    nameChanged ? Name.Trim() : null,
                    descriptionChanged ? Description : null,
                    ownerChanged ? ownerMask : null,
                    nextChanged ? nextMask : null,
                    _owner.SessionToken).ConfigureAwait(true);
                Name = _details.Item.Name;
                Description = _details.Item.Description;
                ApplyMasks(_details.OwnerMask, _details.NextOwnerMask);
                NotifyDetailsChanged();
                DiagnosticsHub.Record("item-properties", "Item properties saved.", new
                {
                    itemId = _itemId,
                    nameChanged,
                    descriptionChanged,
                    owner = $"{ownerMask:x8} -> {_details.OwnerMask:x8}",
                    next = $"{nextMask:x8} -> {_details.NextOwnerMask:x8}",
                });
                Status = "Item properties saved.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                Saved?.Invoke(this, _details.Item.Name);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not save item properties.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task CopyToInventoryAsync()
        {
            var client = _owner.Client;
            if (client is null || _details is null)
            {
                return;
            }

            var rootId = client.Inventory.GetSkeleton(InventorySource.Personal)?.RootId;
            if (rootId is not { } destination || destination == Guid.Empty)
            {
                ErrorMessage = "My Inventory is not loaded yet.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Copying to My Inventory…";
            try
            {
                var copy = await client.Inventory.CopyItemAsync(_itemId, destination, _source, _owner.SessionToken).ConfigureAwait(true);
                Status = $"{copy.Name} copied to My Inventory. Refresh the inventory window to see it.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not copy the item.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ApplyMasks(uint? ownerMask, uint? nextOwnerMask)
        {
            OwnerModify = Has(ownerMask, ObjectPermissionBits.Modify);
            OwnerCopy = Has(ownerMask, ObjectPermissionBits.Copy);
            OwnerTransfer = Has(ownerMask, ObjectPermissionBits.Transfer);
            NextModify = Has(nextOwnerMask, ObjectPermissionBits.Modify);
            NextCopy = Has(nextOwnerMask, ObjectPermissionBits.Copy);
            NextTransfer = Has(nextOwnerMask, ObjectPermissionBits.Transfer);
        }

        private static bool Has(uint? mask, ObjectPermissionBits bit)
        {
            return mask is { } value && (value & (uint)bit) != 0;
        }

        private static uint BuildMask(uint? current, bool modify, bool copy, bool transfer)
        {
            var mask = current ?? 0;
            Set(ref mask, ObjectPermissionBits.Modify, modify);
            Set(ref mask, ObjectPermissionBits.Copy, copy);
            Set(ref mask, ObjectPermissionBits.Transfer, transfer);
            return mask;

            static void Set(ref uint value, ObjectPermissionBits bit, bool enabled)
            {
                if (enabled)
                {
                    value |= (uint)bit;
                }
                else
                {
                    value &= ~(uint)bit;
                }
            }
        }

        private static string DescribeMask(uint? mask)
        {
            if (mask is null)
            {
                return "Not reported";
            }

            var rights = new List<string>(3);
            if (Has(mask, ObjectPermissionBits.Modify)) { rights.Add("modify"); }
            if (Has(mask, ObjectPermissionBits.Copy)) { rights.Add("copy"); }
            if (Has(mask, ObjectPermissionBits.Transfer)) { rights.Add("transfer"); }
            return rights.Count == 0 ? "no modify, copy, or transfer rights" : string.Join(", ", rights);
        }

        private static string DescribeGrant(uint? mask)
        {
            if (mask is null)
            {
                return "unknown rights";
            }

            var rights = new List<string>(3);
            if (Has(mask, ObjectPermissionBits.Modify)) { rights.Add("modify"); }
            if (Has(mask, ObjectPermissionBits.Copy)) { rights.Add("copy"); }
            if (Has(mask, ObjectPermissionBits.Transfer)) { rights.Add("transfer"); }
            return rights.Count == 0 ? "nothing" : string.Join(", ", rights);
        }

        private async Task ResolveCreatorOwnerAsync()
        {
            if (_details is null)
            {
                return;
            }

            var ids = new[] { _details.CreatorId ?? Guid.Empty, _details.OwnerId ?? Guid.Empty }
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var names = await _owner.ResolveResidentNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
            if (_details.CreatorId is { } creatorId && names.TryGetValue(creatorId, out var creatorName))
            {
                _creatorName = creatorName;
            }

            if (_details.OwnerId is { } ownerId && names.TryGetValue(ownerId, out var ownerName))
            {
                _ownerName = ownerName;
            }

            OnPropertyChanged(nameof(CreatorText));
            OnPropertyChanged(nameof(OwnerText));
        }

        private void ViewCreator()
        {
            if (_details?.CreatorId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, CreatorText);
            }
        }

        private void ViewOwner()
        {
            if (_details?.OwnerId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, OwnerText);
            }
        }

        private static string FormatId(Guid? id)
        {
            return id is { } value && value != Guid.Empty ? value.ToString("D") : "Not reported";
        }

        private void NotifyDetailsChanged()
        {
            OnPropertyChanged(nameof(AssetIdText));
            OnPropertyChanged(nameof(CanCopyAssetId));
            OnPropertyChanged(nameof(KindText));
            OnPropertyChanged(nameof(CreatorText));
            OnPropertyChanged(nameof(OwnerText));
            OnPropertyChanged(nameof(CanViewCreator));
            OnPropertyChanged(nameof(CanViewOwner));
            OnPropertyChanged(nameof(CreatedText));
            OnPropertyChanged(nameof(SaleText));
            OnPropertyChanged(nameof(GroupRightsText));
            OnPropertyChanged(nameof(EveryoneRightsText));
            OnPropertyChanged(nameof(PermissionsSummary));
            ViewCreatorCommand.RaiseCanExecuteChanged();
            ViewOwnerCommand.RaiseCanExecuteChanged();
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}

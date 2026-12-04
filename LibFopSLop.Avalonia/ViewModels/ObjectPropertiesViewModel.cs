using System.Globalization;
using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Read-only in-world object and attachment properties with the interaction actions available
    /// from the objects and attachments browsers.
    /// </summary>
    public sealed class ObjectPropertiesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private readonly Guid _objectId;
        private WorldObjectSnapshot? _snapshot;
        private ObjectProperties? _properties;
        private string _name;
        private string _status = "Loading object properties…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private string _ownerName = string.Empty;
        private string _creatorName = string.Empty;

        public ObjectPropertiesViewModel(MainViewModel owner, Guid objectId, string name)
        {
            _owner = owner;
            _objectId = objectId;
            _name = name;
            TouchCommand = new AsyncRelayCommand(
                () => _owner.TouchObjectAsync(_objectId, DisplayName),
                () => IsClickable && IsBusy == false,
                ReportError);
            SitCommand = new AsyncRelayCommand(
                () => _owner.SitOnObjectAsync(_objectId, DisplayName),
                () => IsSittable && IsBusy == false,
                ReportError);
            TakeCommand = new AsyncRelayCommand(
                () => _owner.TakeObjectAsync(_objectId, DisplayName),
                () => IsOwnedByMe && IsBusy == false,
                ReportError);
            PayCommand = new RelayCommand(
                () => _owner.RequestPayAsync(_objectId, DisplayName, isObject: true),
                () => TakesMoney);
            ViewOwnerCommand = new RelayCommand(ViewOwner, () => CanViewOwner);
            ViewCreatorCommand = new RelayCommand(ViewCreator, () => CanViewCreator);
        }

        public string DisplayName => string.IsNullOrWhiteSpace(NameText) ? _name : NameText;
        public string ObjectIdText => _objectId.ToString("D");
        public string ItemIdText => _properties?.ItemId is { } item && item != Guid.Empty ? item.ToString("D") : "Not reported";
        public string AttachmentItemIdText => _snapshot?.AttachmentItemId is { } item && item != Guid.Empty
            ? item.ToString("D")
            : "Not reported";
        public string LocalIdText => _snapshot is { } snapshot
            ? snapshot.LocalId.ToString(CultureInfo.InvariantCulture)
            : "Not reported";
        public string NameText => _properties?.Name is { Length: > 0 } name
            ? name
            : _snapshot?.Properties?.Name is { Length: > 0 } observed
                ? observed
                : _snapshot?.Text ?? _name;
        public string DescriptionText => _properties?.Description is { Length: > 0 } description
            ? description
            : _snapshot?.Properties?.Description is { Length: > 0 } observed
                ? observed
                : "No description.";
        public bool IsGroupOwned => _snapshot?.Flags.HasFlag(ObjectFlags.GroupOwned) == true;
        public string OwnerText => IsGroupOwned
            ? "Group-owned"
            : _properties?.OwnerId is { } id && id != Guid.Empty
                ? string.IsNullOrWhiteSpace(_ownerName) ? id.ToString("D") : _ownerName
                : "Not reported";
        public string CreatorText => _properties?.CreatorId is { } id && id != Guid.Empty
            ? string.IsNullOrWhiteSpace(_creatorName) ? id.ToString("D") : _creatorName
            : "Not reported";
        public string OwnerIdText => _properties?.OwnerId is { } id && id != Guid.Empty ? id.ToString("D") : "Not reported";
        public string CreatorIdText => _properties?.CreatorId is { } id && id != Guid.Empty ? id.ToString("D") : "Not reported";
        public string GroupText => _properties?.GroupId is { } group && group != Guid.Empty
            ? group.ToString("D")
            : _snapshot?.Flags.HasFlag(ObjectFlags.GroupOwned) == true ? "Group-owned" : "Not reported";
        public string KindText => _snapshot is not { } snapshot ? "Object" :
            snapshot.Pcode == 47 ? "Avatar" :
            snapshot.LinksetPrimCount is { } prims ? $"Primitive linkset ({prims} prim{(prims == 1 ? string.Empty : "s")})" :
            "Primitive";
        public string RegionText => _owner.Client?.Regions.Current?.Name ?? "Not reported";
        public string PositionText => _snapshot?.Position is { } position
            ? FormattableString.Invariant($"{position.X:0.##}, {position.Y:0.##}, {position.Z:0.##}")
            : "Not reported";
        public string DistanceText => DistanceBetween() is { } distance
            ? $"{distance:0.#} m"
            : "Distance unknown";
        public string FlagsText => DescribeFlags();
        public bool HasFlagData => _snapshot is not null;
        public bool FlagScripted => HasObjectFlag(ObjectFlags.Scripted);
        public bool FlagTouchable => HasObjectFlag(ObjectFlags.HandlesTouch);
        public bool FlagTakesMoney => HasObjectFlag(ObjectFlags.TakesMoney);
        public bool FlagOwnedByYou => HasObjectFlag(ObjectFlags.OwnedByYou);
        public bool FlagGroupOwned => HasObjectFlag(ObjectFlags.GroupOwned);
        public bool FlagTemporary => HasObjectFlag(ObjectFlags.Temporary);
        public bool FlagPhantom => HasObjectFlag(ObjectFlags.Phantom);
        public bool FlagPhysical => HasObjectFlag(ObjectFlags.Physics);
        public bool HasPermissionData => _properties is not null;
        public bool YouCanModify => HasPermission(_properties?.OwnerMask, ObjectPermissionBits.Modify);
        public bool YouCanCopy => HasPermission(_properties?.OwnerMask, ObjectPermissionBits.Copy);
        public bool YouCanTransfer => HasPermission(_properties?.OwnerMask, ObjectPermissionBits.Transfer);
        public bool EveryoneCanModify => HasPermission(_properties?.EveryoneMask, ObjectPermissionBits.Modify);
        public bool EveryoneCanCopy => HasPermission(_properties?.EveryoneMask, ObjectPermissionBits.Copy);
        public bool EveryoneCanTransfer => HasPermission(_properties?.EveryoneMask, ObjectPermissionBits.Transfer);
        public bool NextOwnerCanModify => HasPermission(_properties?.NextOwnerMask, ObjectPermissionBits.Modify);
        public bool NextOwnerCanCopy => HasPermission(_properties?.NextOwnerMask, ObjectPermissionBits.Copy);
        public bool NextOwnerCanTransfer => HasPermission(_properties?.NextOwnerMask, ObjectPermissionBits.Transfer);
        public string ClickActionText => _snapshot?.ClickAction is { } action ? DescribeClickAction(action) : "Not reported";
        public string TouchText => _properties?.TouchName is { Length: > 0 } touch ? touch : "Not reported";
        public string SitText => _properties?.SitName is { Length: > 0 } sit ? sit : "Not reported";
        public string SaleText => _properties is not { } properties
            ? "Not reported"
            : properties.SaleType switch
            {
                (byte)ObjectSaleType.Original => $"Original for L${properties.SalePrice}",
                (byte)ObjectSaleType.Copy => $"Copy for L${properties.SalePrice}",
                (byte)ObjectSaleType.Contents => $"Contents for L${properties.SalePrice}",
                _ => "Not for sale",
            };
        public string CreatedText => _properties is { CreationDate: > 0 } created
            ? DateTimeOffset.FromUnixTimeSeconds((long)created.CreationDate).LocalDateTime.ToString("g")
            : "Not reported";
        public string PermissionsText => _properties is { } properties
            ? $"You: {DescribeMask(properties.OwnerMask)}. Everyone: {DescribeMask(properties.EveryoneMask)}. Next owner: {DescribeMask(properties.NextOwnerMask)}."
            : "Loading permissions…";
        public string AttachmentText => _snapshot?.AttachmentState is { } state && AttachmentStateCodec.IsAttachment(state)
            ? $"Attached at {InventoryText.AttachmentPointName(AttachmentStateCodec.Decode(state))}"
            : string.Empty;
        public bool HasAttachmentText => AttachmentText.Length > 0;
        public bool IsClickable => _snapshot?.Flags.HasFlag(ObjectFlags.HandlesTouch) == true
            || _snapshot?.ClickAction is ObjectClickAction.Touch or ObjectClickAction.Sit
                or ObjectClickAction.Buy or ObjectClickAction.Pay or ObjectClickAction.Open
                or ObjectClickAction.Play or ObjectClickAction.OpenMedia or ObjectClickAction.Zoom;
        public bool IsSittable => _snapshot?.ClickAction == ObjectClickAction.Sit
            || !string.IsNullOrWhiteSpace(_properties?.SitName);
        public bool IsOwnedByMe => _snapshot?.Flags.HasFlag(ObjectFlags.OwnedByYou) == true
            || _properties?.OwnerId == _owner.SelfId;
        public bool TakesMoney => _snapshot?.Flags.HasFlag(ObjectFlags.TakesMoney) == true
            || _properties?.SaleType is (byte)ObjectSaleType.Original or (byte)ObjectSaleType.Copy or (byte)ObjectSaleType.Contents;
        public bool CanViewOwner => IsGroupOwned == false
            && _properties?.OwnerId is { } ownerId
            && ownerId != Guid.Empty;
        public bool CanViewCreator => _properties?.CreatorId is { } creatorId && creatorId != Guid.Empty;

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
                    RaiseCommands();
                }
            }
        }

        public AsyncRelayCommand TouchCommand { get; }
        public AsyncRelayCommand SitCommand { get; }
        public AsyncRelayCommand TakeCommand { get; }
        public RelayCommand PayCommand { get; }
        public RelayCommand ViewOwnerCommand { get; }
        public RelayCommand ViewCreatorCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                Status = "Object properties unavailable.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading object properties…";
            try
            {
                _snapshot = client.Objects.GetObserved().FirstOrDefault(candidate => candidate.Id == _objectId);
                try
                {
                    _properties = await client.Objects.GetPropertiesAsync(_objectId, _owner.SessionToken).ConfigureAwait(true);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _properties = _snapshot?.Properties;
                    if (_properties is null)
                    {
                        throw;
                    }

                    ErrorMessage = $"Showing the last observed properties: {ErrorText.Describe(exception)}";
                }

                await ResolveNamesAsync().ConfigureAwait(true);
                Status = _snapshot is null
                    ? "This object is no longer in view."
                    : "Object properties loaded.";
                NotifyDetailsChanged();
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load object properties.";
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task ResolveNamesAsync()
        {
            if (_properties is null)
            {
                return;
            }

            var ids = new[] { _properties.OwnerId, _properties.CreatorId }
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            var names = await _owner.ResolveResidentNamesAsync(ids, _owner.SessionToken).ConfigureAwait(true);
            if (names.TryGetValue(_properties.OwnerId, out var ownerName))
            {
                _ownerName = ownerName;
            }

            if (names.TryGetValue(_properties.CreatorId, out var creatorName))
            {
                _creatorName = creatorName;
            }
        }

        private double? DistanceBetween()
        {
            if (_snapshot?.Position is not { } position || _owner.Client?.Avatar.Location is not { } self)
            {
                return null;
            }

            return Vector3.Distance(self.Position, position);
        }

        private bool HasObjectFlag(ObjectFlags flag)
        {
            return _snapshot?.Flags.HasFlag(flag) == true;
        }

        private static bool HasPermission(uint? mask, ObjectPermissionBits permission)
        {
            return mask is { } value && (value & (uint)permission) != 0;
        }

        private string DescribeFlags()
        {
            if (_snapshot is not { } snapshot)
            {
                return "Not reported";
            }

            var flags = new List<string>();
            AddFlag(ObjectFlags.Scripted, "scripted");
            AddFlag(ObjectFlags.HandlesTouch, "touchable");
            AddFlag(ObjectFlags.TakesMoney, "takes money");
            AddFlag(ObjectFlags.OwnedByYou, "owned by you");
            AddFlag(ObjectFlags.GroupOwned, "group-owned");
            AddFlag(ObjectFlags.Temporary, "temporary");
            AddFlag(ObjectFlags.Phantom, "phantom");
            AddFlag(ObjectFlags.Physics, "physical");
            return flags.Count == 0 ? "None" : string.Join(", ", flags);

            void AddFlag(ObjectFlags flag, string label)
            {
                if (snapshot.Flags.HasFlag(flag))
                {
                    flags.Add(label);
                }
            }
        }

        private static string DescribeClickAction(ObjectClickAction action)
        {
            return action switch
            {
                ObjectClickAction.Touch => "Touch",
                ObjectClickAction.Sit => "Sit",
                ObjectClickAction.Buy => "Buy",
                ObjectClickAction.Pay => "Pay",
                ObjectClickAction.Open => "Open",
                ObjectClickAction.Play => "Play",
                ObjectClickAction.OpenMedia => "Open media",
                ObjectClickAction.Zoom => "Zoom",
                ObjectClickAction.Disabled => "Disabled",
                ObjectClickAction.Ignore => "Ignore",
                _ => action.ToString(),
            };
        }

        private static string DescribeMask(uint mask)
        {
            if (mask == 0)
            {
                return "no permissions";
            }

            var parts = new List<string>(3);
            if ((mask & (uint)ObjectPermissionBits.Modify) != 0)
            {
                parts.Add("modify");
            }

            if ((mask & (uint)ObjectPermissionBits.Copy) != 0)
            {
                parts.Add("copy");
            }

            if ((mask & (uint)ObjectPermissionBits.Transfer) != 0)
            {
                parts.Add("transfer");
            }

            return parts.Count == 0 ? "no copy, modify, or transfer" : string.Join(", ", parts);
        }

        private void NotifyDetailsChanged()
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(NameText));
            OnPropertyChanged(nameof(DescriptionText));
            OnPropertyChanged(nameof(ItemIdText));
            OnPropertyChanged(nameof(AttachmentItemIdText));
            OnPropertyChanged(nameof(LocalIdText));
            OnPropertyChanged(nameof(OwnerText));
            OnPropertyChanged(nameof(IsGroupOwned));
            OnPropertyChanged(nameof(CreatorText));
            OnPropertyChanged(nameof(OwnerIdText));
            OnPropertyChanged(nameof(CreatorIdText));
            OnPropertyChanged(nameof(GroupText));
            OnPropertyChanged(nameof(KindText));
            OnPropertyChanged(nameof(RegionText));
            OnPropertyChanged(nameof(PositionText));
            OnPropertyChanged(nameof(DistanceText));
            OnPropertyChanged(nameof(FlagsText));
            OnPropertyChanged(nameof(HasFlagData));
            OnPropertyChanged(nameof(FlagScripted));
            OnPropertyChanged(nameof(FlagTouchable));
            OnPropertyChanged(nameof(FlagTakesMoney));
            OnPropertyChanged(nameof(FlagOwnedByYou));
            OnPropertyChanged(nameof(FlagGroupOwned));
            OnPropertyChanged(nameof(FlagTemporary));
            OnPropertyChanged(nameof(FlagPhantom));
            OnPropertyChanged(nameof(FlagPhysical));
            OnPropertyChanged(nameof(HasPermissionData));
            OnPropertyChanged(nameof(YouCanModify));
            OnPropertyChanged(nameof(YouCanCopy));
            OnPropertyChanged(nameof(YouCanTransfer));
            OnPropertyChanged(nameof(EveryoneCanModify));
            OnPropertyChanged(nameof(EveryoneCanCopy));
            OnPropertyChanged(nameof(EveryoneCanTransfer));
            OnPropertyChanged(nameof(NextOwnerCanModify));
            OnPropertyChanged(nameof(NextOwnerCanCopy));
            OnPropertyChanged(nameof(NextOwnerCanTransfer));
            OnPropertyChanged(nameof(ClickActionText));
            OnPropertyChanged(nameof(TouchText));
            OnPropertyChanged(nameof(SitText));
            OnPropertyChanged(nameof(SaleText));
            OnPropertyChanged(nameof(CreatedText));
            OnPropertyChanged(nameof(PermissionsText));
            OnPropertyChanged(nameof(AttachmentText));
            OnPropertyChanged(nameof(HasAttachmentText));
            OnPropertyChanged(nameof(IsClickable));
            OnPropertyChanged(nameof(IsSittable));
            OnPropertyChanged(nameof(IsOwnedByMe));
            OnPropertyChanged(nameof(TakesMoney));
            OnPropertyChanged(nameof(CanViewOwner));
            OnPropertyChanged(nameof(CanViewCreator));
            RaiseCommands();
        }

        private void RaiseCommands()
        {
            TouchCommand.RaiseCanExecuteChanged();
            SitCommand.RaiseCanExecuteChanged();
            TakeCommand.RaiseCanExecuteChanged();
            PayCommand.RaiseCanExecuteChanged();
            ViewOwnerCommand.RaiseCanExecuteChanged();
            ViewCreatorCommand.RaiseCanExecuteChanged();
        }

        private void ViewOwner()
        {
            if (_properties?.OwnerId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, OwnerText);
            }
        }

        private void ViewCreator()
        {
            if (_properties?.CreatorId is { } id && id != Guid.Empty)
            {
                _owner.RequestResidentProfile(id, CreatorText);
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}

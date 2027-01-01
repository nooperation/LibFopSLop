using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class LandObjectOwnerRow
    {
        public LandObjectOwnerRow(Guid ownerId, string name, bool isGroupOwned, int count, bool online)
        {
            OwnerId = ownerId;
            Name = name;
            IsGroupOwned = isGroupOwned;
            Count = count;
            Online = online;
        }

        public Guid OwnerId { get; }
        public string Name { get; }
        public bool IsGroupOwned { get; }
        public int Count { get; }
        public bool Online { get; }
        public string DisplayName => $"{Name} — {Count} object{(Count == 1 ? string.Empty : "s")}";
        public string AccessibleName => $"{Name}, {(IsGroupOwned ? "group owned" : "resident")}, {Count} object{(Count == 1 ? string.Empty : "s")}{(Online ? ", online" : string.Empty)}";
    }

    public sealed class LandAccessRow
    {
        /// <param name="until">Unix seconds at which the entry ends, 0 for one that stays (llfloaterland.cpp, "always").</param>
        public LandAccessRow(Guid id, string name, int until = 0)
        {
            Id = id;
            Name = name;
            HasEnded = until > 0 && until < TrueTime.UtcNow.ToUnixTimeSeconds();
            Until = until > 0 ? $"until {DateTimeOffset.FromUnixTimeSeconds(until).LocalDateTime:g}" : string.Empty;
        }

        public Guid Id { get; }
        public string Name { get; }
        public string Until { get; }
        public bool HasEnded { get; }
        public string ShownName => Until.Length == 0 ? Name : $"{Name} ({Until})";
        public string AccessibleName => ShownName;
    }

    public sealed class LandExperienceRow
    {
        public LandExperienceRow(Guid id, string name, string description, bool allowed, bool? mature)
        {
            Id = id;
            Name = name;
            Description = description;
            Allowed = allowed;
            Mature = mature;
        }

        public Guid Id { get; }
        public string Name { get; }
        public string Description { get; }
        public bool Allowed { get; }
        public bool? Mature { get; }
        public string StatusText => Allowed ? "Allowed on this parcel" : "Blocked on this parcel";
        public string AccessibleName => $"{Name}, {StatusText}{(Description.Length > 0 ? $", {Description}" : string.Empty)}";
    }

    /// <summary>About Land for the parcel the avatar is standing on, with the official client's sections.</summary>
    public sealed partial class AboutLandViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private SimParcelProperties _parcel;
        private string _status = "Loading land information…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private string _ownerName = "Resolving…";
        private string _covenantText = string.Empty;
        private string _estateName = string.Empty;
        private string _objectsSummary = "No objects are recorded for this parcel.";
        private string _accessSummary = "No access restrictions.";
        private string _environmentSummary = "Loading environment…";
        private string _musicUrl = string.Empty;
        private string _mediaHomePage = string.Empty;
        private string _mediaType = string.Empty;
        private string _mediaDescription = string.Empty;
        private string _mediaTextureIdText = string.Empty;
        private bool _mediaAutoScale;
        private string _mediaWidthText = "0";
        private string _mediaHeightText = "0";
        private bool _mediaLoop;
        private bool _soundLocal;
        private bool _allowAnyAvatarSounds;
        private bool _allowGroupAvatarSounds;
        private bool _voiceEnabled;
        private bool _voiceRestrictedToParcel;
        private bool _obscureMoap;
        private bool _allowTerraform;
        private bool _allowFly;
        private bool _allowBuildEveryone;
        private bool _allowBuildGroup;
        private bool _allowObjectEntryEveryone;
        private bool _allowObjectEntryGroup;
        private bool _allowScriptsEveryone;
        private bool _allowScriptsGroup;
        private bool _safe = true;
        private bool _noPushing;
        private bool _showInSearch;
        private bool _moderateContent;
        private bool _seeAvatars = true;
        private string _snapshotIdText = string.Empty;
        private int _landingTypeIndex = 1;
        private Vector3 _landingLocation;
        private Vector3 _landingLookAt;
        private LandExperienceRow? _selectedExperience;

        public AboutLandViewModel(MainViewModel owner, SimParcelProperties parcel)
        {
            _owner = owner;
            _parcel = parcel;
            RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy && CanEditParcel, ReportError);
            SetLandingPointCommand = new AsyncRelayCommand(SetLandingPointAsync, () => !IsBusy && CanChangeLandingPoint, ReportError);
            ClearLandingPointCommand = new AsyncRelayCommand(ClearLandingPointAsync, () => !IsBusy && CanChangeLandingPoint, ReportError);
            TeleportToLandingPointCommand = new AsyncRelayCommand(TeleportToLandingPointAsync, () => !IsBusy && HasLandingPoint, ReportError);
            ApplyParcel(parcel, notifyComputed: false);
            owner.ParcelObjectOwnersReceived += OnMoreObjectOwners;
        }

        public SimParcelProperties Parcel => _parcel;
        public string WindowTitle => $"About Land — {ParcelName}";
        public string ParcelName => string.IsNullOrWhiteSpace(_parcel.Name) ? "Unnamed parcel" : _parcel.Name;
        public string Description => string.IsNullOrWhiteSpace(_parcel.Description) ? "No parcel description." : _parcel.Description;
        public string RegionName => _owner.RegionName;
        public string PositionText => _owner.PositionText;
        public string AreaText => $"{_parcel.Area:N0} m²";
        public string TrafficText { get; private set; } = "Loading…";
        public string LocalIdText => _parcel.LocalId.ToString(CultureInfo.InvariantCulture);
        public string PrimText => $"{_parcel.TotalPrims:N0} prims in use of {_parcel.MaxPrims:N0}; {_parcel.OwnerPrims:N0} owned by the parcel owner, {_parcel.GroupPrims:N0} group, {_parcel.OtherPrims:N0} other. Prim bonus {_parcel.PrimBonus:0.##}.";
        public string SaleText => _parcel.ForSale ? $"For sale for L${_parcel.SalePrice:N0}." : "Not for sale.";
        public string ClaimDateText => _parcel.ClaimDate > 0
            ? DateTimeOffset.FromUnixTimeSeconds(_parcel.ClaimDate).ToLocalTime().ToString("g")
            : "Unknown";
        public bool IsGroupOwned => _parcel.IsGroupOwned;
        public Guid OwnerId => _parcel.OwnerId;
        public Guid GroupId => _parcel.GroupId;
        public string AccessText => BuildAccessText();

        /// <summary>
        /// The parcel owner can change every setting. A group-owned parcel is editable by a member
        /// whose group powers include the matching parcel ability. The editor shows read-only
        /// controls when neither applies, because the simulator rejects the update otherwise.
        /// </summary>
        public bool IsParcelOwner => _parcel.IsGroupOwned == false && _parcel.OwnerId == _owner.SelfId;

        public ulong ParcelGroupPowers => _owner.Groups
            .FirstOrDefault(group => group.GroupId == _parcel.GroupId)?.Powers ?? 0;

        private bool IsEstateManager => _owner.Client?.Parcels.IsEstateManager == true;

        public bool CanChangeParcelIdentity => IsEstateManager || IsParcelOwner || HasGroupPower(1UL << 18);
        public bool CanChangeLandingPoint => IsEstateManager || IsParcelOwner || HasGroupPower(1UL << 19);
        public bool CanChangeMedia => IsEstateManager || IsParcelOwner || HasGroupPower(1UL << 20);
        public bool CanChangeTerrain => IsEstateManager || IsParcelOwner || HasGroupPower(1UL << 21);
        public bool CanChangeParcelOptions => IsEstateManager || IsParcelOwner || HasGroupPower(1UL << 22);
        public bool CanEditParcel => CanChangeParcelIdentity || CanChangeLandingPoint || CanChangeMedia
            || CanChangeTerrain || CanChangeParcelOptions || CanManageAccess;

        public string ParcelPermissionText => CanEditParcel
            ? string.Empty
            : "You do not have permission to change this parcel. These controls are read-only.";

        public bool ShowParcelPermissionWarning => CanEditParcel == false;

        private bool HasGroupPower(ulong mask)
        {
            return _parcel.IsGroupOwned == true
                && _parcel.GroupId != Guid.Empty
                && (ParcelGroupPowers & mask) != 0;
        }
        public string CovenantSummary => _estateName.Length == 0 ? "Estate covenant" : $"Estate covenant — {_estateName}";
        public string CovenantStatus => CovenantText.Length == 0 ? "This region does not publish a covenant." : string.Empty;

        public IReadOnlyList<string> TeleportRoutingOptions { get; } =
            ["Blocked", "Landing Point", "Anywhere"];

        public string OwnerName
        {
            get => _ownerName;
            private set => SetProperty(ref _ownerName, value);
        }

        public string MusicUrl
        {
            get => _musicUrl;
            set => SetProperty(ref _musicUrl, value);
        }

        public string MediaHomePage
        {
            get => _mediaHomePage;
            set => SetProperty(ref _mediaHomePage, value);
        }

        public string MediaType
        {
            get => _mediaType;
            set => SetProperty(ref _mediaType, value);
        }

        public string MediaDescription
        {
            get => _mediaDescription;
            set => SetProperty(ref _mediaDescription, value);
        }

        public string MediaTextureIdText
        {
            get => _mediaTextureIdText;
            set => SetProperty(ref _mediaTextureIdText, value);
        }

        public bool MediaAutoScale
        {
            get => _mediaAutoScale;
            set => SetProperty(ref _mediaAutoScale, value);
        }

        public string MediaWidthText
        {
            get => _mediaWidthText;
            set => SetProperty(ref _mediaWidthText, value);
        }

        public string MediaHeightText
        {
            get => _mediaHeightText;
            set => SetProperty(ref _mediaHeightText, value);
        }

        public bool MediaLoop
        {
            get => _mediaLoop;
            set => SetProperty(ref _mediaLoop, value);
        }

        public bool SoundLocal
        {
            get => _soundLocal;
            set => SetProperty(ref _soundLocal, value);
        }

        public bool AllowAnyAvatarSounds
        {
            get => _allowAnyAvatarSounds;
            set => SetProperty(ref _allowAnyAvatarSounds, value);
        }

        public bool AllowGroupAvatarSounds
        {
            get => _allowGroupAvatarSounds;
            set => SetProperty(ref _allowGroupAvatarSounds, value);
        }

        public bool VoiceEnabled
        {
            get => _voiceEnabled;
            set => SetProperty(ref _voiceEnabled, value);
        }

        public bool VoiceRestrictedToParcel
        {
            get => _voiceRestrictedToParcel;
            set => SetProperty(ref _voiceRestrictedToParcel, value);
        }

        public bool ObscureMoap
        {
            get => _obscureMoap;
            set => SetProperty(ref _obscureMoap, value);
        }

        public bool AllowTerraform
        {
            get => _allowTerraform;
            set => SetProperty(ref _allowTerraform, value);
        }

        public bool AllowFly
        {
            get => _allowFly;
            set => SetProperty(ref _allowFly, value);
        }

        public bool AllowBuildEveryone
        {
            get => _allowBuildEveryone;
            set => SetProperty(ref _allowBuildEveryone, value);
        }

        public bool AllowBuildGroup
        {
            get => _allowBuildGroup;
            set => SetProperty(ref _allowBuildGroup, value);
        }

        public bool AllowObjectEntryEveryone
        {
            get => _allowObjectEntryEveryone;
            set => SetProperty(ref _allowObjectEntryEveryone, value);
        }

        public bool AllowObjectEntryGroup
        {
            get => _allowObjectEntryGroup;
            set => SetProperty(ref _allowObjectEntryGroup, value);
        }

        public bool AllowScriptsEveryone
        {
            get => _allowScriptsEveryone;
            set => SetProperty(ref _allowScriptsEveryone, value);
        }

        public bool AllowScriptsGroup
        {
            get => _allowScriptsGroup;
            set => SetProperty(ref _allowScriptsGroup, value);
        }

        public bool Safe
        {
            get => _safe;
            set => SetProperty(ref _safe, value);
        }

        public bool NoPushing
        {
            get => _noPushing;
            set => SetProperty(ref _noPushing, value);
        }

        public bool ShowInSearch
        {
            get => _showInSearch;
            set => SetProperty(ref _showInSearch, value);
        }

        public bool ModerateContent
        {
            get => _moderateContent;
            set => SetProperty(ref _moderateContent, value);
        }

        public bool SeeAvatars
        {
            get => _seeAvatars;
            set => SetProperty(ref _seeAvatars, value);
        }

        public string SnapshotIdText
        {
            get => _snapshotIdText;
            set => SetProperty(ref _snapshotIdText, value);
        }

        public int LandingTypeIndex
        {
            get => _landingTypeIndex;
            set => SetProperty(ref _landingTypeIndex, Math.Clamp(value, 0, 2));
        }

        public bool HasLandingPoint => _landingLocation != Vector3.Zero;
        public string LandingPointText => HasLandingPoint
            ? $"{_landingLocation.X:0}, {_landingLocation.Y:0}, {_landingLocation.Z:0}"
            : "None";

        public string CovenantText
        {
            get => _covenantText;
            private set
            {
                if (SetProperty(ref _covenantText, value))
                {
                    OnPropertyChanged(nameof(CovenantStatus));
                }
            }
        }

        public string EstateName
        {
            get => _estateName;
            private set
            {
                if (SetProperty(ref _estateName, value))
                {
                    OnPropertyChanged(nameof(CovenantSummary));
                }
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
                    RefreshCommand.RaiseCanExecuteChanged();
                    SaveCommand.RaiseCanExecuteChanged();
                    SetLandingPointCommand.RaiseCanExecuteChanged();
                    ClearLandingPointCommand.RaiseCanExecuteChanged();
                    TeleportToLandingPointCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string ObjectsSummary
        {
            get => _objectsSummary;
            private set => SetProperty(ref _objectsSummary, value);
        }

        public string AccessSummary
        {
            get => _accessSummary;
            private set => SetProperty(ref _accessSummary, value);
        }

        public string EnvironmentSummary
        {
            get => _environmentSummary;
            private set => SetProperty(ref _environmentSummary, value);
        }

        public LandExperienceRow? SelectedExperience
        {
            get => _selectedExperience;
            set
            {
                if (SetProperty(ref _selectedExperience, value))
                {
                    OnPropertyChanged(nameof(HasSelectedExperience));
                    OnPropertyChanged(nameof(SelectedExperienceSummary));
                }
            }
        }

        public bool HasSelectedExperience => SelectedExperience is not null;
        public string SelectedExperienceSummary => SelectedExperience is null
            ? "Select an experience to see its profile."
            : $"{SelectedExperience.Name}\n\n{SelectedExperience.Description}\n\n{SelectedExperience.StatusText}";

        public ObservableCollection<LandObjectOwnerRow> ObjectOwners { get; } = [];
        public ObservableCollection<LandAccessRow> AllowedResidents { get; } = [];
        public ObservableCollection<LandAccessRow> BannedResidents { get; } = [];
        public ObservableCollection<LandExperienceRow> Experiences { get; } = [];

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand SaveCommand { get; }
        public AsyncRelayCommand SetLandingPointCommand { get; }
        public AsyncRelayCommand ClearLandingPointCommand { get; }
        public AsyncRelayCommand TeleportToLandingPointCommand { get; }

        public event EventHandler<Guid>? ResidentProfileRequested;
        public event EventHandler<Guid>? GroupInfoRequested;

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading land information…";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_owner.SessionToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            var token = timeout.Token;
            try
            {
                await LoadParcelAsync(client, token).ConfigureAwait(true);
                await LoadOwnerAsync(client, token).ConfigureAwait(true);
                await LoadTrafficAsync(client, token).ConfigureAwait(true);
                await LoadRegionTypeAsync(client, token).ConfigureAwait(true);
                await LoadCovenantAsync(client, token).ConfigureAwait(true);
                await LoadObjectsAsync(client, token).ConfigureAwait(true);
                await LoadAccessGroupNameAsync(client, token).ConfigureAwait(true);
                await LoadAccessAsync(client, token).ConfigureAwait(true);
                await LoadExperiencesAsync(client, token).ConfigureAwait(true);
                await LoadEnvironmentAsync(client, token).ConfigureAwait(true);
                Status = "Land information loaded.";
            }
            catch (OperationCanceledException)
            {
                Status = "Land information stopped loading.";
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void OpenOwner()
        {
            if (_parcel.IsGroupOwned && _parcel.GroupId != Guid.Empty)
            {
                GroupInfoRequested?.Invoke(this, _parcel.GroupId);
            }
            else if (_parcel.OwnerId != Guid.Empty)
            {
                ResidentProfileRequested?.Invoke(this, _parcel.OwnerId);
            }
        }

        /// <summary>What the region is sold as, and its rating ("land_type" and "rating" of floater_about_land.xml).</summary>
        public string LandTypeText { get; private set; } = "Not reported";

        public string RatingText { get; private set; } = "Not reported";

        private async Task LoadRegionTypeAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var region = await client.Diagnostics.GetRegionInfoAsync(token).ConfigureAwait(true);
                var rating = MainViewModel.SimAccessName(region.SimAccess);
                LandTypeText = string.IsNullOrEmpty(region.ProductName) ? LandTypeText : region.ProductName;
                RatingText = rating.Length == 0 ? RatingText : rating;
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // Both keep saying that nothing was reported
            }

            OnPropertyChanged(nameof(LandTypeText));
            OnPropertyChanged(nameof(RatingText));
        }

        private async Task LoadTrafficAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_parcel.LocalId <= 0)
            {
                TrafficText = "Not reported";
            }
            else
            {
                try
                {
                    var dwell = await client.Parcels.GetDwellAsync(_parcel.LocalId, token).ConfigureAwait(true);
                    TrafficText = dwell.Dwell.ToString("N0", CultureInfo.CurrentCulture);
                }
                catch (Exception) when (token.IsCancellationRequested == false)
                {
                    TrafficText = "Not reported";
                }
            }

            OnPropertyChanged(nameof(TrafficText));
        }

        private async Task LoadParcelAsync(SecondLifeClient client, CancellationToken token)
        {
            if (_parcel.LocalId <= 0)
            {
                return;
            }

            try
            {
                var refreshed = await client.Parcels
                    .GetParcelByIdAsync(_parcel.LocalId, cancellationToken: token)
                    .ConfigureAwait(true);
                if (refreshed.LocalId == _parcel.LocalId)
                {
                    ApplyParcel(refreshed);
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                // Keep the parcel snapshot that opened the window when a refresh is unavailable.
            }
        }

        private async Task LoadOwnerAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                if (_parcel.IsGroupOwned && _parcel.GroupId != Guid.Empty)
                {
                    var group = client.Names.FindCachedGroupName(_parcel.GroupId)
                        ?? await client.Names.ResolveGroupNameAsync(_parcel.GroupId, token).ConfigureAwait(true);
                    OwnerName = group.Name;
                }
                else if (_parcel.OwnerId != Guid.Empty)
                {
                    var name = await client.Names.ResolveAgentNameAsync(_parcel.OwnerId, token).ConfigureAwait(true);
                    OwnerName = _owner.RlvNameFor(_parcel.OwnerId, name.FullName);
                }
                else
                {
                    OwnerName = "Nobody";
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                OwnerName = _parcel.OwnerId.ToString();
            }
        }

        private async Task LoadCovenantAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var covenant = await client.Parcels.GetCovenantAsync(token).ConfigureAwait(true);
                EstateName = covenant.EstateName;
                CovenantText = await client.Parcels.GetCovenantTextAsync(token).ConfigureAwait(true) ?? string.Empty;
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                CovenantText = string.Empty;
                EstateName = string.Empty;
            }
        }

        private async Task LoadObjectsAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var owners = await client.Parcels.GetObjectOwnersAsync(_parcel.LocalId, cancellationToken: token).ConfigureAwait(true);
                ObjectOwners.Clear();
                await AddOwnersAsync(client, owners, token).ConfigureAwait(true);
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                ObjectsSummary = "The parcel object list could not be loaded.";
            }
        }

        private async Task AddOwnersAsync(SecondLifeClient client, IReadOnlyList<ParcelObjectOwner> owners, CancellationToken token)
        {
            var names = await ResolveOwnerNamesAsync(client, owners, token).ConfigureAwait(true);
            foreach (var owner in owners.Where(owner => ObjectOwners.Any(row => row.OwnerId == owner.OwnerId) == false))
            {
                var name = names.GetValueOrDefault(owner.OwnerId, owner.OwnerId.ToString());
                var row = new LandObjectOwnerRow(
                    owner.OwnerId,
                    owner.IsGroupOwned ? name : _owner.RlvNameFor(owner.OwnerId, name),
                    owner.IsGroupOwned,
                    owner.Count,
                    owner.Online);
                var fewer = ObjectOwners.FirstOrDefault(other => other.Count < row.Count);
                ObjectOwners.Insert(fewer is null ? ObjectOwners.Count : ObjectOwners.IndexOf(fewer), row);
            }

            ObjectsSummary = ObjectOwners.Count == 0
                ? "The region names no owners here. It tells only those who may return the objects."
                : $"{ObjectOwners.Sum(row => row.Count):N0} objects from {ObjectOwners.Count} owner{(ObjectOwners.Count == 1 ? string.Empty : "s")}.";
        }

        private static async Task<IReadOnlyDictionary<Guid, string>> ResolveOwnerNamesAsync(
            SecondLifeClient client,
            IReadOnlyList<ParcelObjectOwner> owners,
            CancellationToken token)
        {
            var names = new Dictionary<Guid, string>();
            var agentIds = owners.Where(owner => owner.IsGroupOwned == false && owner.OwnerId != Guid.Empty)
                .Select(owner => owner.OwnerId)
                .Distinct()
                .ToArray();
            foreach (var batch in agentIds.Chunk(100))
            {
                try
                {
                    var resolved = await client.Names
                        .ResolveAgentNamesAsync(batch, token)
                        .ConfigureAwait(true);
                    foreach (var name in resolved)
                    {
                        names[name.AgentId] = name.FullName;
                    }
                }
                catch (Exception) when (token.IsCancellationRequested == false)
                {
                }
            }

            foreach (var groupId in owners.Where(owner => owner.IsGroupOwned).Select(owner => owner.OwnerId).Distinct())
            {
                try
                {
                    var group = client.Names.FindCachedGroupName(groupId)
                        ?? await client.Names.ResolveGroupNameAsync(groupId, token).ConfigureAwait(true);
                    names[groupId] = group.Name;
                }
                catch (Exception) when (token.IsCancellationRequested == false)
                {
                }
            }

            return names;
        }

        private async Task LoadAccessAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var access = await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Access, cancellationToken: token).ConfigureAwait(true);
                var banned = await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.Ban, cancellationToken: token).ConfigureAwait(true);
                AllowedResidents.Clear();
                BannedResidents.Clear();
                var ids = access.Select(entry => entry.Id)
                    .Concat(banned.Select(entry => entry.Id))
                    .Where(id => id != Guid.Empty)
                    .Distinct()
                    .ToArray();
                var names = new Dictionary<Guid, string>();
                foreach (var batch in ids.Chunk(100))
                {
                    try
                    {
                        var resolved = await client.Names.ResolveAgentNamesAsync(batch, token).ConfigureAwait(true);
                        foreach (var name in resolved)
                        {
                            names[name.AgentId] = name.FullName;
                        }
                    }
                    catch (Exception) when (token.IsCancellationRequested == false)
                    {
                    }
                }

                foreach (var entry in access.Where(entry => entry.Id != Guid.Empty))
                {
                    AllowedResidents.Add(new LandAccessRow(entry.Id, names.GetValueOrDefault(entry.Id, entry.Id.ToString()), entry.Time));
                }

                foreach (var entry in banned.Where(entry => entry.Id != Guid.Empty))
                {
                    BannedResidents.Add(new LandAccessRow(entry.Id, names.GetValueOrDefault(entry.Id, entry.Id.ToString()), entry.Time));
                }

                AccessSummary = AllowedResidents.Count == 0 && BannedResidents.Count == 0
                    ? CanManageAccess || CanManageBans ? "No access or ban entries." : "The region shows no allowed or banned residents here. It may show them only to who manages the land."
                    : $"{AllowedResidents.Count} allowed and {BannedResidents.Count} banned resident{(BannedResidents.Count == 1 ? string.Empty : "s")}.";
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                AccessSummary = "The parcel access lists could not be loaded.";
            }
        }

        private async Task LoadExperiencesAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var allowed = await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.AllowExperience, cancellationToken: token).ConfigureAwait(true);
                var blocked = await client.Parcels.GetAccessListAsync(_parcel.LocalId, ParcelAccessListKind.BlockExperience, cancellationToken: token).ConfigureAwait(true);
                var allowedIds = allowed.Select(entry => entry.Id).Where(id => id != Guid.Empty).Distinct().ToArray();
                var blockedIds = blocked.Select(entry => entry.Id).Where(id => id != Guid.Empty).Distinct().ToArray();
                var all = allowedIds.Concat(blockedIds).Distinct().ToArray();
                var details = new Dictionary<Guid, ExperienceRow>();
                if (all.Length > 0)
                {
                    try
                    {
                        foreach (var row in await client.Experiences.GetManyAsync(all, token).ConfigureAwait(true))
                        {
                            details[row.PublicId] = row;
                        }
                    }
                    catch (Exception) when (token.IsCancellationRequested == false)
                    {
                    }
                }

                Experiences.Clear();
                foreach (var id in allowedIds)
                {
                    var row = details.GetValueOrDefault(id);
                    Experiences.Add(new LandExperienceRow(id, row?.Name ?? id.ToString(), row?.Description ?? string.Empty, allowed: true, row?.Mature));
                }

                foreach (var id in blockedIds)
                {
                    var row = details.GetValueOrDefault(id);
                    Experiences.Add(new LandExperienceRow(id, row?.Name ?? id.ToString(), row?.Description ?? string.Empty, allowed: false, row?.Mature));
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                Experiences.Clear();
            }
        }

        private async Task LoadEnvironmentAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                var environment = await client.Environment.GetParcelAsync(_parcel.LocalId, token).ConfigureAwait(true);
                var names = environment.DayNames.Count > 0
                    ? string.Join(", ", environment.DayNames)
                    : environment.Name ?? "Default environment";
                EnvironmentSummary = $"{names}\nDay length {environment.DayLength:0.##} hours, offset {environment.DayOffset:0.##} hours. {(environment.IsDefault ? "Uses the region default." : "This parcel has its own environment.")} {environment.FrameCount} keyframes in {environment.Tracks.Count} track{(environment.Tracks.Count == 1 ? string.Empty : "s")}.";
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                EnvironmentSummary = "The parcel environment could not be loaded.";
            }
        }

        private async Task SaveAsync()
        {
            await SaveCoreAsync().ConfigureAwait(true);
        }

        private async Task<bool> SaveCoreAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                Status = "Sign in to Second Life first.";
                return false;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving land settings…";
            try
            {
                var updated = BuildParcel();
                await client.Parcels
                    .UpdateParcelPropertiesAsync(updated, cancellationToken: _owner.SessionToken)
                    .ConfigureAwait(true);
                ApplyParcel(updated);
                _owner.ApplyCurrentParcel(updated);
                Status = "Land settings saved.";
                _owner.Announcer.Announce("Land settings saved.", AnnouncementPriority.Polite);
                return true;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ReportError(exception);
                Status = "Land settings could not be saved.";
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SetLandingPointAsync()
        {
            var client = _owner.Client;
            if (client?.Avatar.Location is not { } location)
            {
                Status = "Your current position is not available yet.";
                return;
            }

            _landingLocation = location.Position;
            _landingLookAt = Vector3.UnitY;
            OnPropertyChanged(nameof(HasLandingPoint));
            OnPropertyChanged(nameof(LandingPointText));
            TeleportToLandingPointCommand.RaiseCanExecuteChanged();
            await SaveCoreAsync().ConfigureAwait(true);
        }

        private async Task ClearLandingPointAsync()
        {
            _landingLocation = Vector3.Zero;
            _landingLookAt = Vector3.Zero;
            OnPropertyChanged(nameof(HasLandingPoint));
            OnPropertyChanged(nameof(LandingPointText));
            TeleportToLandingPointCommand.RaiseCanExecuteChanged();
            await SaveCoreAsync().ConfigureAwait(true);
        }

        private async Task TeleportToLandingPointAsync()
        {
            var client = _owner.Client;
            if (client is null || HasLandingPoint == false)
            {
                return;
            }

            try
            {
                var lookAt = _landingLookAt == Vector3.Zero ? Vector3.UnitY : _landingLookAt;
                await client.Movement
                    .TeleportWithinRegionAsync(_landingLocation, lookAt, _owner.SessionToken)
                    .ConfigureAwait(true);
                Status = "Teleported to the parcel landing point.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private SimParcelProperties BuildParcel()
        {
            ValidateText(MusicUrl, "Music URL", 255);
            ValidateText(MediaHomePage, "Media home page", 255);
            ValidateText(MediaType, "Media type", 255);
            ValidateText(MediaDescription, "Media description", 255);
            var textureId = ParseOptionalId(MediaTextureIdText, "Replacement texture");
            var snapshotId = ParseOptionalId(SnapshotIdText, "Snapshot");
            var width = ParseDimension(MediaWidthText, "Media width");
            var height = ParseDimension(MediaHeightText, "Media height");
            var flags = _parcel.ParcelFlags;
            flags = WithFlag(flags, 0, AllowFly);
            flags = WithFlag(flags, 1, AllowScriptsEveryone);
            flags = WithFlag(flags, 4, AllowTerraform);
            flags = WithFlag(flags, 5, Safe == false);
            flags = WithFlag(flags, 6, AllowBuildEveryone);
            flags = WithFlag(flags, 12, ShowInSearch);
            flags = WithFlag(flags, 15, SoundLocal);
            flags = WithFlag(flags, 18, ModerateContent);
            flags = WithFlag(flags, 21, NoPushing);
            flags = WithFlag(flags, 25, AllowScriptsEveryone || AllowScriptsGroup);
            flags = WithFlag(flags, 26, AllowBuildEveryone || AllowBuildGroup);
            flags = WithFlag(flags, 27, AllowObjectEntryEveryone);
            flags = WithFlag(flags, 28, AllowObjectEntryEveryone || AllowObjectEntryGroup);
            flags = WithFlag(flags, 29, VoiceEnabled);
            flags = WithFlag(flags, 30, VoiceRestrictedToParcel == false);
            return _accessRules.ApplyTo(_parcel with
            {
                MusicUrl = MusicUrl.Trim(),
                MediaUrl = MediaHomePage.Trim(),
                MediaType = MediaType.Trim(),
                MediaDescription = MediaDescription.Trim(),
                MediaId = textureId,
                MediaAutoScale = (byte)(MediaAutoScale ? 1 : 0),
                MediaWidth = width,
                MediaHeight = height,
                MediaLoop = (byte)(MediaLoop ? 1 : 0),
                ParcelFlags = flags,
                SeeAvs = SeeAvatars,
                AllowAnyAvSounds = AllowAnyAvatarSounds,
                AllowGroupAvSounds = AllowAnyAvatarSounds || AllowGroupAvatarSounds,
                ObscureMoap = ObscureMoap,
                SnapshotId = snapshotId,
                UserLocation = _landingLocation,
                UserLookAt = _landingLookAt,
                LandingType = (byte)LandingTypeIndex,
            });
        }

        private void ApplyParcel(SimParcelProperties parcel, bool notifyComputed = true)
        {
            _parcel = parcel;
            MusicUrl = parcel.MusicUrl;
            MediaHomePage = parcel.MediaUrl;
            MediaType = parcel.MediaType;
            MediaDescription = parcel.MediaDescription;
            MediaTextureIdText = parcel.MediaId == Guid.Empty ? string.Empty : parcel.MediaId.ToString("D");
            MediaAutoScale = parcel.MediaAutoScale != 0;
            MediaWidthText = parcel.MediaWidth.ToString(CultureInfo.InvariantCulture);
            MediaHeightText = parcel.MediaHeight.ToString(CultureInfo.InvariantCulture);
            MediaLoop = parcel.MediaLoop != 0;
            SoundLocal = parcel.SoundLocal;
            AllowAnyAvatarSounds = parcel.AllowAnyAvSounds ?? false;
            AllowGroupAvatarSounds = parcel.AllowGroupAvSounds ?? false;
            VoiceEnabled = parcel.AllowsVoiceChat;
            VoiceRestrictedToParcel = parcel.UsesEstateVoiceChannel == false;
            ObscureMoap = parcel.ObscureMoap;
            AllowTerraform = parcel.AllowsTerraform;
            AllowFly = parcel.AllowsFly;
            AllowBuildEveryone = parcel.AllowsCreateObjects;
            AllowBuildGroup = parcel.AllowsGroupObjects;
            AllowObjectEntryEveryone = parcel.AllowsAllObjectEntry;
            AllowObjectEntryGroup = parcel.AllowsGroupObjectEntry;
            AllowScriptsEveryone = parcel.AllowsOtherScripts;
            AllowScriptsGroup = parcel.AllowsGroupScripts;
            Safe = parcel.AllowsDamage == false;
            NoPushing = parcel.RestrictsPushObject;
            ShowInSearch = parcel.ShowsInSearch;
            ModerateContent = parcel.IsModeratePublish;
            SeeAvatars = parcel.SeeAvs ?? true;
            SnapshotIdText = parcel.SnapshotId == Guid.Empty ? string.Empty : parcel.SnapshotId.ToString("D");
            _landingLocation = parcel.UserLocation;
            _landingLookAt = parcel.UserLookAt;
            LandingTypeIndex = parcel.LandingType;
            _accessRules = ParcelAccessRules.From(parcel);
            if (notifyComputed == false)
            {
                return;
            }

            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(ParcelName));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(AreaText));
            OnPropertyChanged(nameof(LocalIdText));
            OnPropertyChanged(nameof(PrimText));
            OnPropertyChanged(nameof(SaleText));
            OnPropertyChanged(nameof(ClaimDateText));
            OnPropertyChanged(nameof(IsGroupOwned));
            OnPropertyChanged(nameof(OwnerId));
            OnPropertyChanged(nameof(GroupId));
            OnPropertyChanged(nameof(AccessText));
            NotifyAccess();
            OnPropertyChanged(nameof(HasLandingPoint));
            OnPropertyChanged(nameof(LandingPointText));
            NotifyObjects();
            OnPropertyChanged(nameof(IsParcelOwner));
            OnPropertyChanged(nameof(ParcelGroupPowers));
            OnPropertyChanged(nameof(CanChangeParcelIdentity));
            OnPropertyChanged(nameof(CanChangeLandingPoint));
            OnPropertyChanged(nameof(CanChangeMedia));
            OnPropertyChanged(nameof(CanChangeTerrain));
            OnPropertyChanged(nameof(CanChangeParcelOptions));
            OnPropertyChanged(nameof(CanEditParcel));
            OnPropertyChanged(nameof(ParcelPermissionText));
            OnPropertyChanged(nameof(ShowParcelPermissionWarning));
            SaveCommand.RaiseCanExecuteChanged();
            SetLandingPointCommand.RaiseCanExecuteChanged();
            ClearLandingPointCommand.RaiseCanExecuteChanged();
            TeleportToLandingPointCommand.RaiseCanExecuteChanged();
        }

        private string BuildAccessText()
        {
            var lines = new List<string>(5);
            if (_parcel.DenyAnonymous)
            {
                lines.Add("Anonymous residents are denied.");
            }

            if (_parcel.DenyIdentified)
            {
                lines.Add("Residents without payment information are denied.");
            }

            if (_parcel.DenyTransacted)
            {
                lines.Add("Residents who have not transacted are denied.");
            }

            if (_parcel.UsesAccessList)
            {
                lines.Add("An access list is in use.");
            }

            if (_parcel.UsesBanList)
            {
                lines.Add("A ban list is in use.");
            }

            if (_parcel.UsesPassList)
            {
                lines.Add("Land passes are in use.");
            }

            return lines.Count == 0 ? "No access restrictions." : string.Join(Environment.NewLine, lines);
        }

        private static uint WithFlag(uint flags, int bit, bool value)
        {
            return value ? flags | (1u << bit) : flags & ~(1u << bit);
        }

        private static int ParseDimension(string text, string label)
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) == false || value is < 0 or > 1024)
            {
                throw new InvalidOperationException($"{label} must be a number from 0 to 1024.");
            }

            return value;
        }

        private static Guid ParseOptionalId(string text, string label)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Guid.Empty;
            }

            if (Guid.TryParseExact(text.Trim(), "D", out var id) == false || id == Guid.Empty)
            {
                throw new InvalidOperationException($"{label} must be a valid UUID or left empty.");
            }

            return id;
        }

        private static void ValidateText(string text, string label, int maximumBytes)
        {
            if (Encoding.UTF8.GetByteCount(text.Trim()) > maximumBytes)
            {
                throw new InvalidOperationException($"{label} must be at most {maximumBytes} bytes.");
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "Land information could not be loaded.";
        }
    }
}

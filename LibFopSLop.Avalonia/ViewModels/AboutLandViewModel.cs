using System.Collections.ObjectModel;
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
        public LandAccessRow(Guid id, string name)
        {
            Id = id;
            Name = name;
        }

        public Guid Id { get; }
        public string Name { get; }
        public string AccessibleName => Name;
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
    public sealed class AboutLandViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _status = "Loading land information…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private string _ownerName = "Resolving…";
        private string _ownerText = string.Empty;
        private string _covenantText = string.Empty;
        private string _estateName = string.Empty;
        private string _objectsSummary = "No objects are recorded for this parcel.";
        private string _accessSummary = "No access restrictions.";
        private string _environmentSummary = "Loading environment…";
        private LandExperienceRow? _selectedExperience;

        public AboutLandViewModel(MainViewModel owner, SimParcelProperties parcel)
        {
            _owner = owner;
            Parcel = parcel;
            RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
            PlayMusicCommand = new RelayCommand(
                () => PlayMusicRequested?.Invoke(this, EventArgs.Empty),
                () => string.IsNullOrEmpty(Parcel.MusicUrl) == false);
            StopMusicCommand = new RelayCommand(() => StopMusicRequested?.Invoke(this, EventArgs.Empty));
        }

        public SimParcelProperties Parcel { get; }
        public string WindowTitle => $"About Land — {ParcelName}";
        public string ParcelName => string.IsNullOrWhiteSpace(Parcel.Name) ? "Unnamed parcel" : Parcel.Name;
        public string Description => string.IsNullOrWhiteSpace(Parcel.Description) ? "No parcel description." : Parcel.Description;
        public string RegionName => _owner.RegionName;
        public string PositionText => _owner.PositionText;
        public string AreaText => $"{Parcel.Area:N0} m²";
        public string LocalIdText => Parcel.LocalId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public string PrimText => $"{Parcel.TotalPrims:N0} prims in use of {Parcel.MaxPrims:N0}; {Parcel.OwnerPrims:N0} owned by the parcel owner, {Parcel.GroupPrims:N0} group, {Parcel.OtherPrims:N0} other. Prim bonus {Parcel.PrimBonus:0.##}.";
        public string SaleText => Parcel.ForSale ? $"For sale for L${Parcel.SalePrice:N0}." : "Not for sale.";
        public string ClaimDateText => Parcel.ClaimDate > 0
            ? DateTimeOffset.FromUnixTimeSeconds(Parcel.ClaimDate).ToLocalTime().ToString("g")
            : "Unknown";
        public bool IsGroupOwned => Parcel.IsGroupOwned;
        public Guid OwnerId => Parcel.OwnerId;
        public Guid GroupId => Parcel.GroupId;
        public string MusicUrl => Parcel.MusicUrl.Length == 0 ? "No music stream." : Parcel.MusicUrl;
        public string MediaUrl => string.IsNullOrWhiteSpace(Parcel.MediaCurrentUrl) ? Parcel.MediaUrl : Parcel.MediaCurrentUrl!;
        public string MediaType => Parcel.MediaType.Length == 0 ? "Unknown" : Parcel.MediaType;
        public string MediaDescription => Parcel.MediaDescription.Length == 0 ? "No media description." : Parcel.MediaDescription;
        public string MediaSizeText => $"{Parcel.MediaWidth} by {Parcel.MediaHeight}; auto scale {(Parcel.MediaAutoScale != 0 ? "on" : "off")}; loop {(Parcel.MediaLoop != 0 ? "on" : "off")}.";
        public string SoundText => Parcel.SoundLocal
            ? "Sounds in this parcel are heard only by people inside it."
            : "Sounds are not restricted to this parcel.";
        public string AccessText => BuildAccessText();
        public string FlagsText => BuildFlagsText();
        public string OptionsSummary => string.Join(Environment.NewLine, new[]
        {
            $"Fly: {Yes(Parcel.AllowsFly)}",
            $"Create objects: {Yes(Parcel.AllowsCreateObjects)}",
            $"Run other residents' scripts: {Yes(Parcel.AllowsOtherScripts)}",
            $"Run group scripts: {Yes(Parcel.AllowsGroupScripts)}",
            $"Create group objects: {Yes(Parcel.AllowsGroupObjects)}",
            $"Voice chat: {Yes(Parcel.AllowsVoiceChat)}",
            $"Terraform: {Yes(Parcel.AllowsTerraform)}",
            $"Deed to group: {Yes(Parcel.AllowsDeedToGroup)}",
            $"Push objects restricted: {Yes(Parcel.RestrictsPushObject)}",
        });
        public string CovenantSummary => _estateName.Length == 0 ? "Estate covenant" : $"Estate covenant — {_estateName}";
        public string CovenantStatus => CovenantText.Length == 0 ? "This region does not publish a covenant." : string.Empty;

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
                }
            }
        }

        public string OwnerName
        {
            get => _ownerName;
            private set
            {
                if (SetProperty(ref _ownerName, value))
                {
                    OnPropertyChanged(nameof(OwnerText));
                }
            }
        }

        public string OwnerText
        {
            get => _ownerText;
            private set => SetProperty(ref _ownerText, value);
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
        public RelayCommand PlayMusicCommand { get; }
        public RelayCommand StopMusicCommand { get; }

        public event EventHandler<Guid>? ResidentProfileRequested;
        public event EventHandler<Guid>? GroupInfoRequested;
        public event EventHandler? PlayMusicRequested;
        public event EventHandler? StopMusicRequested;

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
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var token = timeout.Token;
            try
            {
                await LoadOwnerAsync(client, token).ConfigureAwait(true);
                await LoadCovenantAsync(client, token).ConfigureAwait(true);
                await LoadObjectsAsync(client, token).ConfigureAwait(true);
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
            if (Parcel.IsGroupOwned && Parcel.GroupId != Guid.Empty)
            {
                GroupInfoRequested?.Invoke(this, Parcel.GroupId);
            }
            else if (Parcel.OwnerId != Guid.Empty)
            {
                ResidentProfileRequested?.Invoke(this, Parcel.OwnerId);
            }
        }

        private async Task LoadOwnerAsync(SecondLifeClient client, CancellationToken token)
        {
            try
            {
                if (Parcel.IsGroupOwned && Parcel.GroupId != Guid.Empty)
                {
                    var group = client.Names.FindCachedGroupName(Parcel.GroupId)
                        ?? await client.Names.ResolveGroupNameAsync(Parcel.GroupId, token).ConfigureAwait(true);
                    OwnerName = group.Name;
                    OwnerText = $"Group owned by {group.Name}.";
                }
                else if (Parcel.OwnerId != Guid.Empty)
                {
                    var name = await client.Names.ResolveAgentNameAsync(Parcel.OwnerId, token).ConfigureAwait(true);
                    OwnerName = name.FullName;
                    OwnerText = $"Owned by {name.FullName}.";
                }
                else
                {
                    OwnerName = "Nobody";
                    OwnerText = "This parcel has no owner.";
                }
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                OwnerName = Parcel.OwnerId.ToString();
                OwnerText = "The owner name could not be resolved.";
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
                var owners = await client.Parcels.GetObjectOwnersAsync(Parcel.LocalId, cancellationToken: token).ConfigureAwait(true);
                ObjectOwners.Clear();
                var names = await ResolveOwnerNamesAsync(client, owners, token).ConfigureAwait(true);
                foreach (var owner in owners.OrderByDescending(entry => entry.Count))
                {
                    ObjectOwners.Add(new LandObjectOwnerRow(
                        owner.OwnerId,
                        names.GetValueOrDefault(owner.OwnerId, owner.OwnerId.ToString()),
                        owner.IsGroupOwned,
                        owner.Count,
                        owner.Online));
                }

                ObjectsSummary = ObjectOwners.Count == 0
                    ? "No objects are recorded for this parcel."
                    : $"{ObjectOwners.Sum(row => row.Count):N0} objects from {ObjectOwners.Count} owner{(ObjectOwners.Count == 1 ? string.Empty : "s")}.";
            }
            catch (Exception) when (token.IsCancellationRequested == false)
            {
                ObjectsSummary = "The parcel object list could not be loaded.";
            }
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
                var access = await client.Parcels.GetAccessListAsync(Parcel.LocalId, ParcelAccessListKind.Access, cancellationToken: token).ConfigureAwait(true);
                var banned = await client.Parcels.GetAccessListAsync(Parcel.LocalId, ParcelAccessListKind.Ban, cancellationToken: token).ConfigureAwait(true);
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
                    AllowedResidents.Add(new LandAccessRow(entry.Id, names.GetValueOrDefault(entry.Id, entry.Id.ToString())));
                }

                foreach (var entry in banned.Where(entry => entry.Id != Guid.Empty))
                {
                    BannedResidents.Add(new LandAccessRow(entry.Id, names.GetValueOrDefault(entry.Id, entry.Id.ToString())));
                }

                AccessSummary = AllowedResidents.Count == 0 && BannedResidents.Count == 0
                    ? "No access or ban entries."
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
                var allowed = await client.Parcels.GetAccessListAsync(Parcel.LocalId, ParcelAccessListKind.AllowExperience, cancellationToken: token).ConfigureAwait(true);
                var blocked = await client.Parcels.GetAccessListAsync(Parcel.LocalId, ParcelAccessListKind.BlockExperience, cancellationToken: token).ConfigureAwait(true);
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
                var environment = await client.Environment.GetParcelAsync(Parcel.LocalId, token).ConfigureAwait(true);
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

        private string BuildAccessText()
        {
            var lines = new List<string>(5);
            if (Parcel.DenyAnonymous)
            {
                lines.Add("Anonymous residents are denied.");
            }

            if (Parcel.DenyIdentified)
            {
                lines.Add("Residents without payment information are denied.");
            }

            if (Parcel.DenyTransacted)
            {
                lines.Add("Residents who have not transacted are denied.");
            }

            if (Parcel.UsesAccessList)
            {
                lines.Add("An access list is in use.");
            }

            if (Parcel.UsesBanList)
            {
                lines.Add("A ban list is in use.");
            }

            if (Parcel.UsesPassList)
            {
                lines.Add("Land passes are in use.");
            }

            return lines.Count == 0 ? "No access restrictions." : string.Join(Environment.NewLine, lines);
        }

        private string BuildFlagsText()
        {
            var lines = new List<string>();
            if (Parcel.ForSale)
            {
                lines.Add($"For sale for L${Parcel.SalePrice:N0}");
            }

            if (Parcel.AllowsVoiceChat)
            {
                lines.Add("Voice chat enabled");
            }

            if (Parcel.AllowsFly)
            {
                lines.Add("Flying enabled");
            }

            if (Parcel.AllowsCreateObjects)
            {
                lines.Add("Object creation enabled");
            }

            if (Parcel.SoundLocal)
            {
                lines.Add("Sound is parcel-local");
            }

            return lines.Count == 0 ? "No special parcel flags." : string.Join(Environment.NewLine, lines);
        }

        private static string Yes(bool value) => value ? "yes" : "no";

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "Land information could not be loaded.";
        }
    }
}

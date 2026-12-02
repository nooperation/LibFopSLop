using Avalonia.Media;
using Avalonia.Media.Immutable;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>A friend as shown in the People tab.</summary>
    public sealed class FriendViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private string _username = string.Empty;
        private string _displayName = string.Empty;
        private bool _online;
        private uint _rightsTo;
        private uint _rightsFrom;
        private string _locationText = string.Empty;
        private bool _isTracked;

        public FriendViewModel(MainViewModel owner, Guid agentId, string name, bool online, uint rightsTo, uint rightsFrom)
        {
            _owner = owner;
            AgentId = agentId;
            _name = name;
            _online = online;
            _rightsTo = rightsTo;
            _rightsFrom = rightsFrom;
            InstantMessageCommand = new RelayCommand(() => _owner.OpenDirectMessage(AgentId, FormattedName));
            ProfileCommand = new RelayCommand(() => _owner.RequestResidentProfile(AgentId, Name));
            TrackCommand = new AsyncRelayCommand(() => _owner.TrackFriendAsync(this));
            TerminateCommand = new AsyncRelayCommand(() => _owner.TerminateFriendshipAsync(this));
            RightsCommand = new RelayCommand(() => _owner.RequestFriendRights(this));
        }

        public Guid AgentId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(FormattedName));
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool Online
        {
            get => _online;
            private set
            {
                if (SetProperty(ref _online, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(StatusText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string FormattedName => _owner.FormatResidentName(Name, _username, _displayName);
        public string DisplayName => Online ? FormattedName : $"{FormattedName} (offline)";
        public string StatusText => Online ? "Online" : "Offline";

        public uint RightsTo
        {
            get => _rightsTo;
            private set
            {
                if (SetProperty(ref _rightsTo, value))
                {
                    OnPropertyChanged(nameof(RightsText));
                }
            }
        }

        public uint RightsFrom
        {
            get => _rightsFrom;
            private set => SetProperty(ref _rightsFrom, value);
        }

        public string RightsText
        {
            get
            {
                var parts = new List<string>();
                if ((RightsTo & 1) != 0)
                {
                    parts.Add("sees your online status");
                }

                if ((RightsTo & 2) != 0)
                {
                    parts.Add("sees your map location");
                }

                if ((RightsTo & 4) != 0)
                {
                    parts.Add("may modify your objects");
                }
                return parts.Count == 0 ? "No granted rights" : string.Join(", ", parts);
            }
        }

        public string LocationText
        {
            get => _locationText;
            private set => SetProperty(ref _locationText, value);
        }

        public bool IsTracked
        {
            get => _isTracked;
            private set => SetProperty(ref _isTracked, value);
        }

        public string AccessibleName => $"{FormattedName}, {StatusText}{(LocationText.Length > 0 ? $", {LocationText}" : string.Empty)}";

        public RelayCommand InstantMessageCommand { get; }
        public RelayCommand ProfileCommand { get; }
        public AsyncRelayCommand TrackCommand { get; }
        public AsyncRelayCommand TerminateCommand { get; }
        public RelayCommand RightsCommand { get; }

        public void UpdateName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                Name = name;
            }
        }

        public void UpdateDisplayName(string? username, string? displayName)
        {
            _username = username ?? string.Empty;
            _displayName = displayName ?? string.Empty;
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshNameFormat()
        {
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void UpdatePresence(bool online)
        {
            Online = online;
        }

        public void UpdateRights(uint rightsTo, uint rightsFrom)
        {
            RightsTo = rightsTo;
            RightsFrom = rightsFrom;
        }

        public void UpdateLocation(string text, bool tracked)
        {
            LocationText = text;
            IsTracked = tracked;
        }
    }

    /// <summary>A group membership as shown in the Groups tab.</summary>
    public sealed class GroupViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private ulong _powers;
        private int _contribution;
        private bool _acceptNotices;
        private bool _isActive;

        public GroupViewModel(
            MainViewModel owner,
            Guid groupId,
            string name,
            ulong powers,
            int contribution,
            bool acceptNotices,
            bool isActive)
        {
            _owner = owner;
            GroupId = groupId;
            _name = name;
            _powers = powers;
            _contribution = contribution;
            _acceptNotices = acceptNotices;
            _isActive = isActive;
            OpenChatCommand = new AsyncRelayCommand(() => _owner.OpenGroupChatAsync(this));
            InfoCommand = new RelayCommand(() => _owner.RequestGroupInfo(GroupId, Name));
            NoticesCommand = new RelayCommand(() => _owner.RequestGroupNotices(GroupId, Name));
            ActivateCommand = new AsyncRelayCommand(() => _owner.ActivateGroupAsync(this), () => !IsActive);
            LeaveCommand = new AsyncRelayCommand(() => _owner.LeaveGroupAsync(this));
        }

        public Guid GroupId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (SetProperty(ref _isActive, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                    ActivateCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public ulong Powers
        {
            get => _powers;
            private set => SetProperty(ref _powers, value);
        }

        public int Contribution
        {
            get => _contribution;
            private set => SetProperty(ref _contribution, value);
        }

        public bool AcceptNotices
        {
            get => _acceptNotices;
            private set => SetProperty(ref _acceptNotices, value);
        }

        public string DisplayName => IsActive ? $"{Name} (active)" : Name;
        public string AccessibleName => IsActive ? $"{Name}, active group" : $"{Name}, not active";

        public AsyncRelayCommand OpenChatCommand { get; }
        public RelayCommand InfoCommand { get; }
        public RelayCommand NoticesCommand { get; }
        public AsyncRelayCommand ActivateCommand { get; }
        public AsyncRelayCommand LeaveCommand { get; }

        public void UpdateMembership(string name, ulong powers, int contribution, bool acceptNotices)
        {
            Name = name;
            Powers = powers;
            Contribution = contribution;
            AcceptNotices = acceptNotices;
        }
    }

    /// <summary>An avatar observed in the region.</summary>
    public sealed class RadarAvatarViewModel : ObservableObject
    {
        private static readonly IBrush[] InitialBrushes =
        [
            new ImmutableSolidColorBrush(Color.Parse("#3D7DD8")),
            new ImmutableSolidColorBrush(Color.Parse("#25935F")),
            new ImmutableSolidColorBrush(Color.Parse("#B64E86")),
            new ImmutableSolidColorBrush(Color.Parse("#8E6BC8")),
            new ImmutableSolidColorBrush(Color.Parse("#2B8F98")),
            new ImmutableSolidColorBrush(Color.Parse("#C0611F")),
            new ImmutableSolidColorBrush(Color.Parse("#5E6B7A")),
        ];

        private readonly MainViewModel _owner;
        private string _name;
        private string _username = string.Empty;
        private string _displayName = string.Empty;
        private string _positionText = string.Empty;
        private System.Numerics.Vector3? _position;
        private double? _distance;
        private bool _isFriend;

        public RadarAvatarViewModel(MainViewModel owner, Guid agentId, string name)
        {
            _owner = owner;
            AgentId = agentId;
            _name = name;
            InstantMessageCommand = new RelayCommand(() => _owner.OpenDirectMessage(AgentId, FormattedName));
            ProfileCommand = new RelayCommand(() => _owner.RequestResidentProfile(AgentId, Name));
            OfferTeleportCommand = new AsyncRelayCommand(() => _owner.OfferTeleportToAsync(AgentId, Name));
            PayCommand = new RelayCommand(() => _owner.RequestPayAsync(AgentId, Name));
        }

        public Guid AgentId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(FormattedName));
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string FormattedName => Name.Length == 0
            ? "Resolving name…"
            : _owner.FormatResidentName(Name, _username, _displayName);
        public string DisplayName => FormattedName;
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();
        public IBrush InitialBrush => InitialBrushes[(AgentId.GetHashCode() & 0x7FFFFFFF) % InitialBrushes.Length];

        public string PositionText
        {
            get => _positionText;
            private set
            {
                if (SetProperty(ref _positionText, value))
                {
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public System.Numerics.Vector3? Position
        {
            get => _position;
            private set => SetProperty(ref _position, value);
        }

        public double? Distance
        {
            get => _distance;
            private set
            {
                if (SetProperty(ref _distance, value))
                {
                    OnPropertyChanged(nameof(DistanceText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DistanceText => Distance is { } distance ? $"{distance:0} m" : string.Empty;

        public bool IsFriend
        {
            get => _isFriend;
            set
            {
                if (SetProperty(ref _isFriend, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(Initial));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string AccessibleName
        {
            get
            {
                var name = Name.Length == 0 ? "unknown avatar" : FormattedName;
                var friend = IsFriend ? ", friend" : string.Empty;
                var distance = Distance is { } d ? $", {d:0} meters away" : string.Empty;
                return $"{name}{friend}{distance}";
            }
        }

        public RelayCommand InstantMessageCommand { get; }
        public RelayCommand ProfileCommand { get; }
        public AsyncRelayCommand OfferTeleportCommand { get; }
        public RelayCommand PayCommand { get; }

        public void UpdateDisplayName(string? username, string? displayName)
        {
            _username = username ?? string.Empty;
            _displayName = displayName ?? string.Empty;
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void RefreshNameFormat()
        {
            OnPropertyChanged(nameof(FormattedName));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(AccessibleName));
        }

        public void Update(string name, string positionText, double? distance, bool isFriend, System.Numerics.Vector3? position = null)
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                Name = name;
            }

            PositionText = positionText;
            Position = position;
            Distance = distance;
            IsFriend = isFriend;
        }
    }

    /// <summary>A non-avatar object observed in the region.</summary>
    public sealed class RadarObjectViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _name;
        private string _description;
        private string _positionText = string.Empty;
        private double? _distance;
        private string _ownerText = string.Empty;

        public RadarObjectViewModel(MainViewModel owner, Guid objectId, uint localId, string name, string description)
        {
            _owner = owner;
            ObjectId = objectId;
            LocalId = localId;
            _name = name;
            _description = description;
            TouchCommand = new AsyncRelayCommand(() => _owner.TouchObjectAsync(this));
            SitCommand = new AsyncRelayCommand(() => _owner.SitOnObjectAsync(this));
            PayCommand = new RelayCommand(() => _owner.RequestPayAsync(ObjectId, Name, isObject: true));
            TakeCommand = new AsyncRelayCommand(() => _owner.TakeObjectAsync(this));
            DetailsCommand = new RelayCommand(() => _owner.ShowObjectDetails(this));
        }

        public Guid ObjectId { get; }
        public uint LocalId { get; }

        public string Name
        {
            get => _name;
            private set
            {
                if (SetProperty(ref _name, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string Description
        {
            get => _description;
            private set => SetProperty(ref _description, value);
        }

        public string DisplayName => Name.Length == 0 ? "Unnamed object" : Name;

        public string PositionText
        {
            get => _positionText;
            private set => SetProperty(ref _positionText, value);
        }

        public double? Distance
        {
            get => _distance;
            private set
            {
                if (SetProperty(ref _distance, value))
                {
                    OnPropertyChanged(nameof(DistanceText));
                    OnPropertyChanged(nameof(AccessibleName));
                }
            }
        }

        public string DistanceText => Distance is { } distance ? $"{distance:0} m" : string.Empty;

        public string OwnerText
        {
            get => _ownerText;
            private set => SetProperty(ref _ownerText, value);
        }

        public string AccessibleName
        {
            get
            {
                var description = Description.Length == 0 ? string.Empty : $", {Description}";
                var distance = Distance is { } d ? $", {d:0} meters away" : string.Empty;
                return $"{DisplayName}{description}{distance}";
            }
        }

        public AsyncRelayCommand TouchCommand { get; }
        public AsyncRelayCommand SitCommand { get; }
        public RelayCommand PayCommand { get; }
        public AsyncRelayCommand TakeCommand { get; }
        public RelayCommand DetailsCommand { get; }

        public void Update(string name, string description, string positionText, double? distance, string ownerText)
        {
            Name = name;
            Description = description;
            PositionText = positionText;
            Distance = distance;
            OwnerText = ownerText;
        }
    }
}

using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One row of an object's task inventory in the contents window.</summary>
    public sealed class ObjectContentsItemViewModel
    {
        public ObjectContentsItemViewModel(ObjectInventoryItem item)
        {
            var details = item.Details;
            Name = string.IsNullOrWhiteSpace(details.Item.Name) ? "(unnamed)" : details.Item.Name;
            ItemId = details.Item.Id;
            IsScript = details.Item.InventoryType == 10;
            Runtime = item.Runtime;
            Running = item.Running;
            Kind = InventoryText.AssetKind(details.Item.AssetType, details.Item.InventoryType);
            ItemIdText = details.Item.Id.ToString("D");
            AssetIdText = details.AssetId is { } asset && asset != Guid.Empty ? asset.ToString("D") : "Not reported";
            CreatorText = details.CreatorId is { } creator && creator != Guid.Empty ? creator.ToString("D") : "Not reported";
            Description = details.Item.Description;
            var states = new List<string>(3);
            if (item.Running == true)
            {
                states.Add("running");
            }
            else if (item.Running == false)
            {
                states.Add("stopped");
            }

            if (item.Faulted == true)
            {
                states.Add("faulted");
            }

            if (string.IsNullOrWhiteSpace(item.Runtime) == false)
            {
                states.Add(item.Runtime);
            }

            StateText = string.Join(" · ", states);
        }

        public string Name { get; }
        public Guid ItemId { get; }

        /// <summary>An LSL script (inventory type 10): double-click opens it in the in-object script editor.</summary>
        public bool IsScript { get; }

        public string? Runtime { get; }
        public bool? Running { get; }
        public string Kind { get; }
        public string ItemIdText { get; }
        public string AssetIdText { get; }
        public string CreatorText { get; }
        public string Description { get; }
        public string StateText { get; }
        public string Summary => StateText.Length == 0 ? Kind : $"{Kind} · {StateText}";
        public bool HasDescription => Description.Length > 0;
    }

    /// <summary>
    /// The object-contents window (the official "openobject" floater): reads the root object's task
    /// inventory through the library's AIS reader (with the legacy RequestInventory fallback) and lists
    /// the items. Opened by the Open click action and the context menu's Open entry after
    /// LLViewerObject::allowOpen passes.
    /// </summary>
    public sealed class ObjectContentsViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private Guid _objectId;
        private string _objectName;
        private string _status = "Loading contents…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private ObjectContentsItemViewModel? _selectedItem;
        private int _loadVersion;

        public ObjectContentsViewModel(MainViewModel owner, Guid objectId, string objectName)
        {
            _owner = owner;
            _objectId = objectId;
            _objectName = objectName;
            RefreshCommand = new AsyncRelayCommand(LoadAsync, () => IsBusy == false, ReportError);
        }

        public string Title => $"Contents — {_objectName}";
        public string ObjectIdText => _objectId.ToString("D");
        public Guid ObjectId => _objectId;
        public string ObjectName => _objectName;
        public ObservableCollection<ObjectContentsItemViewModel> Items { get; } = [];
        public AsyncRelayCommand RefreshCommand { get; }

        public ObjectContentsItemViewModel? SelectedItem
        {
            get => _selectedItem;
            set => SetProperty(ref _selectedItem, value);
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

        /// <summary>Retargets an already-open window at another openable object and reloads.</summary>
        public async Task ShowObjectAsync(Guid objectId, string objectName)
        {
            _objectId = objectId;
            _objectName = objectName;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(ObjectIdText));
            Items.Clear();
            SelectedItem = null;
            await LoadAsync().ConfigureAwait(true);
        }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                Status = "This object's contents cannot be read while signed out.";
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            // A retarget or refresh supersedes an in-flight read; its results are discarded.
            var version = ++_loadVersion;
            var objectId = _objectId;
            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading contents…";
            Items.Clear();
            SelectedItem = null;
            try
            {
                var snapshot = await client.Objects
                    .GetInventoryAsync(objectId, _owner.SessionToken)
                    .ConfigureAwait(true);
                if (version != _loadVersion)
                {
                    return;
                }

                foreach (var item in snapshot.Items)
                {
                    Items.Add(new ObjectContentsItemViewModel(item));
                }

                Status = Items.Count == 0
                    ? "This object's contents are empty."
                    : Items.Count == 1 ? "1 item." : $"{Items.Count} items.";
                DiagnosticsHub.Record("object", "Object contents read.", new
                {
                    objectId,
                    serial = snapshot.Serial,
                    items = Items.Count,
                });
            }
            catch (Exception exception) when (_owner.SessionToken.IsCancellationRequested == false)
            {
                if (version == _loadVersion)
                {
                    ErrorMessage = ErrorText.Describe(exception);
                    Status = "Could not read the object's contents.";
                }
            }
            finally
            {
                if (version == _loadVersion)
                {
                    IsBusy = false;
                }
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            Status = "Could not read the object's contents.";
        }
    }
}

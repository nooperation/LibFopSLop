using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class MuteEntryRow
    {
        public MuteEntryRow(ObjectMuteEntry entry)
        {
            Entry = entry;
        }

        public ObjectMuteEntry Entry { get; }
        public string Name => string.IsNullOrWhiteSpace(Entry.Name) ? "(unnamed mute)" : Entry.Name;
        public string TypeText => Entry.Type switch
        {
            ObjectMuteType.ByName => "Muted by name",
            ObjectMuteType.Agent => "Resident",
            ObjectMuteType.Object => "Object",
            ObjectMuteType.Group => "Group",
            ObjectMuteType.External => "External",
            _ => Entry.Type.ToString(),
        };

        public string AccessibleName => $"{Name}, {TypeText}";
    }

    /// <summary>The server-side mute list, with removal and mute-by-name.</summary>
    public sealed class MutesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private MuteEntryRow? _selectedEntry;
        private string _status = "Loading the mute list…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;

        public MutesViewModel(MainViewModel owner)
        {
            _owner = owner;
            RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
            RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => SelectedEntry is not null && !IsBusy, ReportError);
            AddCommand = new AsyncRelayCommand(AddByNameAsync, () => !IsBusy, ReportError);
            BlockObjectByNameCommand = new AsyncRelayCommand(PromptBlockObjectByNameAsync, () => !IsBusy, ReportError);
        }

        /// <summary>MuteListLimit (settings.xml), the most entries LLMuteList::add accepts.</summary>
        public const int MuteListLimit = 1000;

        public ObservableCollection<MuteEntryRow> Entries { get; } = [];

        public MuteEntryRow? SelectedEntry
        {
            get => _selectedEntry;
            set
            {
                if (SetProperty(ref _selectedEntry, value))
                {
                    RemoveCommand.RaiseCanExecuteChanged();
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
                    RemoveCommand.RaiseCanExecuteChanged();
                    AddCommand.RaiseCanExecuteChanged();
                    BlockObjectByNameCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand RemoveCommand { get; }
        public AsyncRelayCommand AddCommand { get; }

        /// <summary>The Blocked panel's "Block object by name" (LLFloaterGetBlockedObjectName, llpanelblockedlist.cpp:251-330).</summary>
        public AsyncRelayCommand BlockObjectByNameCommand { get; }

        public Func<string, string, string, Task<string?>>? PromptTextAsync { get; set; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Loading the server mute list…";
            try
            {
                if (!client.Chat.HasLoadedServerMuteList)
                {
                    await client.Chat.RequestServerMuteListAsync(_owner.SessionToken).ConfigureAwait(true);
                    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
                    while (!client.Chat.HasLoadedServerMuteList && DateTimeOffset.UtcNow < deadline)
                    {
                        await Task.Delay(250, _owner.SessionToken).ConfigureAwait(true);
                    }
                }

                Entries.Clear();
                foreach (var entry in client.Chat.ServerMutes.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    Entries.Add(new MuteEntryRow(entry));
                }

                SelectedEntry = Entries.FirstOrDefault();
                Status = client.Chat.HasLoadedServerMuteList
                    ? $"{Entries.Count} muted entries."
                    : "The server mute list did not arrive. Local mutes may still apply.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "The mute list could not be loaded.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task RemoveAsync()
        {
            var client = _owner.Client;
            if (client is null || SelectedEntry is not { } entry)
            {
                return;
            }

            try
            {
                await client.Chat.RemoveServerMuteAsync(entry.Entry.Id, entry.Entry.Name, _owner.SessionToken).ConfigureAwait(true);
                Entries.Remove(entry);
                SelectedEntry = Entries.FirstOrDefault();
                Status = $"Unmuted {entry.Name}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        private async Task AddByNameAsync()
        {
            if (PromptTextAsync is null)
            {
                return;
            }

            var name = await PromptTextAsync("Mute resident", "Resident name (First Last)", string.Empty).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            var muted = await _owner.MuteResidentByNameAsync(name).ConfigureAwait(true);
            if (muted == true)
            {
                await LoadAsync().ConfigureAwait(true);
            }
        }

        private async Task PromptBlockObjectByNameAsync()
        {
            if (PromptTextAsync is null)
            {
                return;
            }

            var name = await PromptTextAsync("Block object by name", "Object name:", string.Empty).ConfigureAwait(true);
            await BlockObjectByNameAsync(name).ConfigureAwait(true);
        }

        /// <summary>
        /// callbackBlockByName + LLMuteList::add for BY_NAME (llmutelist.cpp:359-397): empty text does nothing, the list limit
        /// and a duplicate name are refused, otherwise a null-id by-name mute is sent. The name is used as typed.
        /// </summary>
        public async Task<bool> BlockObjectByNameAsync(string? name)
        {
            var client = _owner.Client;
            if (client is null || string.IsNullOrEmpty(name))
            {
                return false;
            }

            var refusal = ByNameRefusal(client.Chat.ServerMutes, name);
            if (refusal is not null)
            {
                ErrorMessage = refusal;
                _owner.Announcer.Announce(refusal, AnnouncementPriority.Assertive);
                DiagnosticsHub.Record("mutes", "Block by name refused.", new { name, refusal });
                return false;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            try
            {
                await client.Chat.AddServerMuteAsync(Guid.Empty, name, ObjectMuteType.ByName, 0, _owner.SessionToken).ConfigureAwait(true);
                _owner.Announcer.Announce($"Blocked objects named {name}.", AnnouncementPriority.Polite);
                DiagnosticsHub.Record("mutes", "Blocked by name.", new { name });
            }
            finally
            {
                IsBusy = false;
            }

            await LoadAsync().ConfigureAwait(true);
            SelectedEntry = Entries.FirstOrDefault(row => row.Entry.Type == ObjectMuteType.ByName && string.Equals(row.Entry.Name, name, StringComparison.Ordinal));
            return true;
        }

        /// <summary>MuteLimitReached at the limit, MuteByNameFailed for a by-name entry already listed, else null.</summary>
        internal static string? ByNameRefusal(IReadOnlyList<ObjectMuteEntry> mutes, string name)
        {
            if (mutes.Count >= MuteListLimit)
            {
                return $"Unable to add new entry to block list because you reached the limit of {MuteListLimit} entries.";
            }

            return mutes.Any(mute => mute.Id == Guid.Empty && string.Equals(mute.Name, name, StringComparison.Ordinal))
                ? "You already have blocked this name."
                : null;
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}

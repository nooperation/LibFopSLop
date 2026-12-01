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
        }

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
                }
            }
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand RemoveCommand { get; }
        public AsyncRelayCommand AddCommand { get; }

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

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}

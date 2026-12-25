using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed class MuteEntryRow
    {
        public MuteEntryRow(ObjectMuteEntry entry, string until = "")
        {
            Entry = entry;
            Until = until;
        }

        /// <summary>When a timed block ends; empty for a lasting one.</summary>
        public string Until { get; }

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

        public bool IsResident => Entry.Type == ObjectMuteType.Agent;

        public string Details => (IsResident ? $"{TypeText} · {DescribeChannels(Entry.Flags)}" : TypeText) + (Until.Length > 0 ? $" until {Until}" : string.Empty);

        public string AccessibleName => $"{Name}, {Details}";

        /// <summary>What a resident's entry blocks: a set flag bit means that the channel is allowed (LLMute).</summary>
        public static string DescribeChannels(uint flags)
        {
            var blocked = new List<string>(4);
            if ((flags & ObjectMuteFlags.DontMuteTextChat) == 0)
            {
                blocked.Add("text");
            }

            if ((flags & ObjectMuteFlags.DontMuteVoiceChat) == 0)
            {
                blocked.Add("voice");
            }

            if ((flags & ObjectMuteFlags.DontMuteParticles) == 0)
            {
                blocked.Add("particles");
            }

            if ((flags & ObjectMuteFlags.MuteObjectSounds) == 0)
            {
                blocked.Add("object sounds");
            }

            return blocked.Count switch
            {
                4 => "everything blocked",
                0 => "nothing blocked",
                1 => $"{blocked[0]} blocked",
                _ => $"{string.Join(", ", blocked.Take(blocked.Count - 1))} and {blocked[^1]} blocked",
            };
        }

        /// <summary>The rows a filter leaves (any part of the name, llblocklist.cpp findInsensitive), by name or by kind and name.</summary>
        internal static IReadOnlyList<MuteEntryRow> Arrange(IEnumerable<ObjectMuteEntry> entries, string filter, bool byKind, Func<Guid, string>? until = null)
        {
            var wanted = filter.TrimStart();
            var rows = entries
                .Select(entry => new MuteEntryRow(entry, until?.Invoke(entry.Id) ?? string.Empty))
                .Where(row => wanted.Length == 0 || row.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase));
            var sorted = byKind
                ? rows.OrderBy(static row => row.Entry.Type).ThenBy(static row => row.Name, StringComparer.CurrentCultureIgnoreCase)
                : rows.OrderBy(static row => row.Name, StringComparer.CurrentCultureIgnoreCase);
            return sorted.ToArray();
        }
    }

    /// <summary>The server-side mute list, with removal and mute-by-name.</summary>
    public sealed class MutesViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private MuteEntryRow? _selectedEntry;
        private string _status = "Loading the mute list…";
        private string _errorMessage = string.Empty;
        private string _filter = string.Empty;
        private bool _isBusy;

        public MutesViewModel(MainViewModel owner)
        {
            _owner = owner;
            OpenProfileCommand = new RelayCommand(OpenProfile, () => SelectedEntry?.IsResident == true);
            RefreshCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
            RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => SelectedEntry is not null && !IsBusy, ReportError);
            AddCommand = new AsyncRelayCommand(AddByNameAsync, () => !IsBusy, ReportError);
            BlockObjectByNameCommand = new AsyncRelayCommand(PromptBlockObjectByNameAsync, () => !IsBusy, ReportError);
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => !IsBusy, ReportError);
            LoadFileCommand = new AsyncRelayCommand(LoadFileAsync, () => !IsBusy, ReportError);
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
                    OpenProfileCommand.RaiseCanExecuteChanged();
                    OnPropertyChanged(nameof(HasSelectedResident));
                    RaiseChannels();
                }
            }
        }

        /// <summary>Shows only the entries whose name contains this text.</summary>
        public string Filter
        {
            get => _filter;
            set
            {
                if (SetProperty(ref _filter, value ?? string.Empty))
                {
                    ShowEntries();
                }
            }
        }

        /// <summary>0 by name, 1 by kind.</summary>
        public int SortIndex
        {
            get => _owner.Settings.MuteListByKind ? 1 : 0;
            set
            {
                if (value is 0 or 1 && value != SortIndex)
                {
                    _owner.Settings.MuteListByKind = value == 1;
                    _owner.Settings.Save();
                    OnPropertyChanged();
                    ShowEntries();
                }
            }
        }

        /// <summary>The channel choices apply to residents only (LLBlockList::isMenuItemVisible).</summary>
        public bool HasSelectedResident => SelectedEntry?.IsResident == true;

        public bool BlocksText
        {
            get => Blocks(ObjectMuteFlags.DontMuteTextChat);
            set => SetChannel(ObjectMuteFlags.DontMuteTextChat, value);
        }

        public bool BlocksVoice
        {
            get => Blocks(ObjectMuteFlags.DontMuteVoiceChat);
            set => SetChannel(ObjectMuteFlags.DontMuteVoiceChat, value);
        }

        public bool BlocksParticles
        {
            get => Blocks(ObjectMuteFlags.DontMuteParticles);
            set => SetChannel(ObjectMuteFlags.DontMuteParticles, value);
        }

        public bool BlocksObjectSounds
        {
            get => Blocks(ObjectMuteFlags.MuteObjectSounds);
            set => SetChannel(ObjectMuteFlags.MuteObjectSounds, value);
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
                    SaveCommand.RaiseCanExecuteChanged();
                    LoadFileCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand RemoveCommand { get; }
        public AsyncRelayCommand AddCommand { get; }
        public RelayCommand OpenProfileCommand { get; }

        /// <summary>The Blocked panel's "Block object by name" (LLFloaterGetBlockedObjectName, llpanelblockedlist.cpp:251-330).</summary>
        public AsyncRelayCommand BlockObjectByNameCommand { get; }

        public Func<string, string, string, Task<string?>>? PromptTextAsync { get; set; }

        public AsyncRelayCommand SaveCommand { get; }

        public AsyncRelayCommand LoadFileCommand { get; }

        /// <summary>Assigned by the window: asks where to save, null when called off.</summary>
        public Func<string, Task<string?>>? SaveRequested { get; set; }

        /// <summary>Assigned by the window: asks for a file to read, null when called off.</summary>
        public Func<Task<string?>>? OpenRequested { get; set; }

        /// <summary>Set when the window closes, which ends adding from a file.</summary>
        public CancellationToken Closed { get; set; }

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

                ShowEntries();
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
                if (entry.Entry.Id == Guid.Empty)
                {
                    await client.Chat.RemoveServerMuteByNameAsync(entry.Entry.Name, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await client.Chat.RemoveServerMuteAsync(entry.Entry.Id, entry.Entry.Name, _owner.SessionToken).ConfigureAwait(true);
                }

                ShowEntries();
                Status = $"Unmuted {entry.Name}.";
                DiagnosticsHub.Record("mutes", "Unmuted.", new { entry.Entry.Id, entry.Entry.Name, kind = entry.Entry.Type.ToString() });
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }

        /// <summary>Shows the block list as it is now, keeping the selected entry (or the one that took its place).</summary>
        public void ShowEntries()
        {
            if (_owner.Client is not { } client)
            {
                Entries.Clear();
                SelectedEntry = null;
                Status = "Sign in to see the mute list.";
                return;
            }

            var mutes = client.Chat.ServerMutes;
            var rows = MuteEntryRow.Arrange(
                mutes,
                Filter,
                _owner.Settings.MuteListByKind,
                id => _owner.BlockedUntil(id) is { } end ? TimedBlock.UntilText(end, DateTimeOffset.Now) : string.Empty);
            var selected = SelectedEntry?.Entry;
            var place = SelectedEntry is { } row ? Entries.IndexOf(row) : 0;
            Entries.Clear();
            foreach (var entry in rows)
            {
                Entries.Add(entry);
            }

            SelectedEntry = Entries.FirstOrDefault(entry => selected is not null && entry.Entry.Id == selected.Id
                    && (selected.Id != Guid.Empty || entry.Entry.Name == selected.Name))
                ?? (Entries.Count == 0 ? null : Entries[Math.Clamp(place, 0, Entries.Count - 1)]);
            Status = client.Chat.HasLoadedServerMuteList == false
                ? "The server mute list did not arrive. Local mutes may still apply."
                : rows.Count == mutes.Count
                    ? $"{mutes.Count} of at most {MuteListLimit} entries."
                    : $"{rows.Count} of {mutes.Count} entries match.";
        }

        private void OpenProfile()
        {
            if (SelectedEntry is { IsResident: true } row)
            {
                _owner.RequestResidentProfile(row.Entry.Id, row.Entry.Name);
            }
        }

        private bool Blocks(uint channel) => SelectedEntry is { IsResident: true } row && (row.Entry.Flags & channel) == 0;

        private async void SetChannel(uint channel, bool block)
        {
            if (SelectedEntry is { IsResident: true } row && block != Blocks(channel))
            {
                await SetChannelAsync(row.Entry, channel, block).ConfigureAwait(true);
            }

            RaiseChannels();
        }

        /// <summary>
        /// <c>LLBlockList::toggleMute</c>: blocks or allows one channel of a listed resident. Allowing the last blocked
        /// channel takes the resident off the list (<c>LLMuteList::remove</c>).
        /// </summary>
        public async Task<bool> SetChannelAsync(ObjectMuteEntry entry, uint channel, bool block)
        {
            if (_owner.Client is not { } client || IsBusy)
            {
                return false;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            try
            {
                if (block)
                {
                    await client.Chat.AddServerMuteAsync(entry.Id, entry.Name, entry.Type, channel, _owner.SessionToken).ConfigureAwait(true);
                }
                else
                {
                    await client.Chat.RemoveServerMuteFlagsAsync(entry, channel, _owner.SessionToken).ConfigureAwait(true);
                }

                var now = client.Chat.ServerMutes.FirstOrDefault(mute => mute.Id == entry.Id);
                ShowEntries();
                Status = now is null ? $"Unmuted {entry.Name}." : $"{entry.Name}: {MuteEntryRow.DescribeChannels(now.Flags)}.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
                DiagnosticsHub.Record("mutes", "Mute channel changed.", new { entry.Id, entry.Name, channel, block, flags = now?.Flags });
                return true;
            }
            catch (Exception exception)
            {
                ReportError(exception);
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RaiseChannels()
        {
            OnPropertyChanged(nameof(BlocksText));
            OnPropertyChanged(nameof(BlocksVoice));
            OnPropertyChanged(nameof(BlocksParticles));
            OnPropertyChanged(nameof(BlocksObjectSounds));
        }

        private async Task AddByNameAsync()
        {
            if (_owner.PickResidentsAsync is not { } pick)
            {
                return;
            }

            var picker = _owner.CreateResidentPicker(new ResidentPickerRequest("Mute residents", "Choose whose chat, messages and voice you do not want to notice.", "Mute")
            {
                Excluded = _owner.Client?.Chat.ServerMutes.Where(static mute => mute.Type == ObjectMuteType.Agent).Select(static mute => mute.Id).ToHashSet() ?? [],
            });
            if (await pick(picker).ConfigureAwait(true) is not { Residents.Count: > 0 } picked)
            {
                return;
            }

            foreach (var resident in picked.Residents)
            {
                await _owner.BlockResidentAsync(resident.AgentId, resident.Name, confirm: false).ConfigureAwait(true);
            }

            await LoadAsync().ConfigureAwait(true);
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

        private async Task SaveAsync()
        {
            if (_owner.Client is { } client && SaveRequested is not null && await SaveRequested("mute list.txt").ConfigureAwait(true) is { } path)
            {
                await SaveToAsync(client, path).ConfigureAwait(true);
            }
        }

        internal async Task SaveToAsync(SecondLifeClient client, string path)
        {
            if (client.Chat.HasLoadedServerMuteList == false)
            {
                // Saving what is known so far would look like the whole list.
                ErrorMessage = "The mute list has not arrived yet. Use Refresh and try again.";
                return;
            }

            ErrorMessage = string.Empty;
            var mutes = client.Chat.ServerMutes;
            if (mutes.Count == 0)
            {
                Status = "The mute list is empty, so there is nothing to save.";
                return;
            }

            await File.WriteAllTextAsync(path, MuteListFile.Write(mutes)).ConfigureAwait(true);
            Status = $"{Count(mutes.Count)} saved in {Path.GetFileName(path)}.";
            DiagnosticsHub.Record("mutes", "Saved to a file.", new { mutes.Count });
            _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
        }

        private async Task LoadFileAsync()
        {
            if (OpenRequested is not null && await OpenRequested().ConfigureAwait(true) is { } path)
            {
                await AddFromFileAsync(path).ConfigureAwait(true);
            }
        }

        /// <summary>
        /// Adds the entries of a file that are not on the list yet. Entries already there stay as they are, and nothing is
        /// taken off the list.
        /// </summary>
        public async Task AddFromFileAsync(string path)
        {
            if (_owner.Client is not { } client || _owner.ConfirmAsync is not { } confirm)
            {
                return;
            }

            if (client.Chat.HasLoadedServerMuteList == false)
            {
                ErrorMessage = "The mute list has not arrived yet. Use Refresh and try again.";
                return;
            }

            ErrorMessage = string.Empty;
            if (new FileInfo(path).Length > LargestFile)
            {
                ErrorMessage = $"{Path.GetFileName(path)} is too large to be a mute list.";
                return;
            }

            var file = MuteListFile.Read(await File.ReadAllBytesAsync(path).ConfigureAwait(true));
            if (file.Count == 0)
            {
                ErrorMessage = $"{Path.GetFileName(path)} holds no mute list.";
                return;
            }

            var mutes = client.Chat.ServerMutes;
            var (add, known, refused) = PlanFile(file, mutes, _owner.SelfId);
            var left = MuteListLimit - mutes.Count;
            var tooMany = Math.Max(0, add.Count - left);
            var parts = new List<string> { add.Count == 0 ? "Nothing in the file is new." : $"{Count(add.Count - tooMany)} will be muted." };
            if (known > 0)
            {
                parts.Add($"{Count(known)} {(known == 1 ? "is" : "are")} on the list already and will not change.");
            }

            if (refused > 0)
            {
                parts.Add($"{Count(refused)} cannot be muted (yourself or Linden Lab staff).");
            }

            if (tooMany > 0)
            {
                parts.Add($"{Count(tooMany)} will be left out, as the list holds at most {MuteListLimit}.");
            }

            var text = string.Join(" ", parts);
            if (add.Count - tooMany <= 0)
            {
                Status = text;
                return;
            }

            if (await confirm("Add to the mute list?", text).ConfigureAwait(true) == false)
            {
                return;
            }

            IsBusy = true;
            var added = 0;
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(Closed, _owner.SessionToken);
                foreach (var entry in add.Take(left))
                {
                    if (added > 0)
                    {
                        // One message each; a long list goes out slowly rather than all at once.
                        await Task.Delay(s_betweenEntries, stop.Token).ConfigureAwait(true);
                    }

                    // The call takes the channels to block, an entry holds the ones it allows.
                    await client.Chat.AddServerMuteAsync(entry.Id, entry.Name, entry.Type, entry.Flags == 0 ? 0 : ObjectMuteFlags.All & ~entry.Flags, stop.Token).ConfigureAwait(true);
                    added++;
                    Status = $"Muting {added} of {Math.Min(add.Count, left)}…";
                }

                ShowEntries();
                Status = $"{Count(added)} added to the mute list.";
                _owner.Announcer.Announce(Status, AnnouncementPriority.Polite);
            }
            catch (OperationCanceledException)
            {
                Status = $"Stopped after {Count(added)}.";
            }
            finally
            {
                IsBusy = false;
                DiagnosticsHub.Record("mutes", "Added from a file.", new { file = file.Count, added, known, refused, tooMany });
            }
        }

        private const long LargestFile = 4 * 1024 * 1024;
        private static readonly TimeSpan s_betweenEntries = TimeSpan.FromMilliseconds(200);

        private static string Count(int count) => count == 1 ? "1 entry" : $"{count:N0} entries";

        /// <summary>What a file adds to the list, how much of it is there already and how much the list never takes.</summary>
        internal static (IReadOnlyList<ObjectMuteEntry> Add, int Known, int Refused) PlanFile(IReadOnlyList<ObjectMuteEntry> file, IReadOnlyList<ObjectMuteEntry> list, Guid self)
        {
            var listed = list.Select(Key).ToHashSet();
            var add = new List<ObjectMuteEntry>();
            var known = 0;
            var refused = 0;
            foreach (var entry in file)
            {
                var blocksNothing = entry.Type != ObjectMuteType.ByName && entry.Flags == ObjectMuteFlags.All;
                var linden = entry.Type == ObjectMuteType.Agent && LindenNames.IsLinden(entry.Name) && (entry.Flags & ObjectMuteFlags.DontMuteTextChat) == 0;
                if (entry.Id == self && entry.Type == ObjectMuteType.Agent || linden)
                {
                    refused++;
                }
                else if (blocksNothing == false)
                {
                    if (listed.Add(Key(entry)))
                    {
                        add.Add(entry);
                    }
                    else
                    {
                        known++;
                    }
                }
            }

            return (add, known, refused);

            static (Guid Id, string Name) Key(ObjectMuteEntry entry) => entry.Id == Guid.Empty ? (Guid.Empty, entry.Name) : (entry.Id, string.Empty);
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
            _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
        }
    }
}

using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    public enum EditorKind
    {
        Notecard,
        Script,
    }

    /// <summary>Reads and saves one notecard or script from personal inventory.</summary>
    public sealed class EditorViewModel : ObservableObject
    {
        private readonly MainViewModel _owner;
        private string _text = string.Empty;
        private string _status = "Loading…";
        private string _errorMessage = string.Empty;
        private bool _isBusy;
        private bool _canSave;

        public EditorViewModel(MainViewModel owner, Guid itemId, string name, EditorKind kind, InventorySource source)
        {
            _owner = owner;
            ItemId = itemId;
            ItemName = name;
            Kind = kind;
            Source = source;
            _canSave = source == InventorySource.Personal;
            SaveCommand = new AsyncRelayCommand(SaveAsync, () => CanSave && !IsBusy, ReportError);
            ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy, ReportError);
        }

        public Guid ItemId { get; }
        public string ItemName { get; }
        public EditorKind Kind { get; }
        public InventorySource Source { get; }
        public string WindowTitle => $"{(Kind == EditorKind.Notecard ? "Notecard" : "Script")} — {ItemName}";
        public bool IsScript => Kind == EditorKind.Script;

        public string Text
        {
            get => _text;
            set => SetProperty(ref _text, value);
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
                    SaveCommand.RaiseCanExecuteChanged();
                    ReloadCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanSave
        {
            get => _canSave;
            private set
            {
                if (SetProperty(ref _canSave, value))
                {
                    SaveCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public AsyncRelayCommand SaveCommand { get; }
        public AsyncRelayCommand ReloadCommand { get; }

        public async Task LoadAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                ErrorMessage = "Sign in to Second Life first.";
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = Kind == EditorKind.Notecard ? "Reading notecard…" : "Reading script…";
            try
            {
                if (Source != InventorySource.Personal)
                {
                    Text = "Library items are read-only in this viewer.";
                    CanSave = false;
                    Status = "Library item.";
                    return;
                }

                if (Kind == EditorKind.Notecard)
                {
                    var notecard = await client.Inventory.GetNotecardAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
                    Text = notecard.Text;
                    if (notecard.AssetId == Guid.Empty)
                    {
                        Status = "New notecard. Save to create its first asset.";
                    }
                    else if (notecard.HasUnparsedEmbeddedItems)
                    {
                        CanSave = false;
                        Status = "Notecard loaded read-only: its embedded-item block could not be decoded.";
                    }
                    else
                    {
                        Status = "Notecard loaded.";
                    }
                }
                else
                {
                    var script = await client.Inventory.GetScriptSourceAsync(ItemId, _owner.SessionToken).ConfigureAwait(true);
                    Text = script.Source;
                    Status = "Script loaded.";
                }
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not load the item.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task SaveAsync()
        {
            var client = _owner.Client;
            if (client is null)
            {
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            Status = "Saving…";
            try
            {
                if (Kind == EditorKind.Notecard)
                {
                    await client.Inventory.SaveNotecardAsync(ItemId, Text, _owner.SessionToken).ConfigureAwait(true);
                    Status = "Notecard saved.";
                    _owner.Announcer.Announce("Notecard saved.", AnnouncementPriority.Polite);
                }
                else
                {
                    var result = await client.Inventory.UploadScriptAsync(ItemId, Text, _owner.SessionToken).ConfigureAwait(true);
                    if (result.Compiled)
                    {
                        Status = "Script compiled and saved.";
                        _owner.Announcer.Announce("Script compiled and saved.", AnnouncementPriority.Polite);
                    }
                    else
                    {
                        ErrorMessage = result.Errors.Count == 0
                            ? "The script did not compile."
                            : string.Join(Environment.NewLine, result.Errors);
                        Status = "Script did not compile.";
                        _owner.Announcer.Announce("The script did not compile. See the errors in the editor.", AnnouncementPriority.Assertive);
                    }
                }
            }
            catch (Exception exception)
            {
                ErrorMessage = ErrorText.Describe(exception);
                Status = "Could not save the item.";
                _owner.Announcer.Announce(ErrorMessage, AnnouncementPriority.Assertive);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ReportError(Exception exception)
        {
            ErrorMessage = ErrorText.Describe(exception);
        }
    }
}

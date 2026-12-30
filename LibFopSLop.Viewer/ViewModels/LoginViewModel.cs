using System.Collections.ObjectModel;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record LoginRequest(string AccountName, string Password, string StartLocation);

    /// <summary>State and validation for the sign-in form.</summary>
    public sealed class LoginViewModel : ObservableObject
    {
        private readonly ViewerSettings _settings;
        private string _accountName;
        private string _password = string.Empty;
        private string? _startOnce;
        private string _startLocation;
        private bool _rememberAccount;
        private bool _rememberPassword;
        private bool _isBusy;
        private string _statusText = string.Empty;
        private string _errorMessage = string.Empty;
        private int _savedAccountIndex = -1;
        private bool _isWrongPassword;

        public LoginViewModel(ViewerSettings settings)
        {
            _settings = settings;
            _accountName = settings.RememberAccount ? settings.AccountName : string.Empty;
            _startLocation = string.IsNullOrWhiteSpace(settings.StartLocation) ? "last" : settings.StartLocation;
            _rememberAccount = settings.RememberAccount;
            _rememberPassword = settings.RememberPassword && CredentialProtector.IsAvailable;
            if (_rememberPassword && settings.ProtectedPassword is not null)
            {
                _password = CredentialProtector.Unprotect(settings.ProtectedPassword) ?? string.Empty;
            }

            RefreshSavedAccounts();
            ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => CanConnect, OnConnectionError);
            CancelCommand = new RelayCommand(() => CancelRequested?.Invoke(), () => IsBusy);
        }

        public IReadOnlyList<string> WorldOptions { get; } = ["Everything", "Lite: less detail, for weak computers", "Ultra-lite: as fast as possible, for old computers", "Chat only: no 3D world, just your worn HUDs"];

        /// <summary>
        /// How much of the 3D world is loaded, as an index of <see cref="WorldOptions"/>. Asked for here because after the
        /// sign-in it is too late: a busy region is loaded within seconds.
        /// </summary>
        public int WorldIndex
        {
            get => _settings.WorldHudOnly ? 3 : _settings.WorldLiteMode == false ? 0 : _settings.WorldUltraLite ? 2 : 1;
            set
            {
                if (value is < 0 or > 3 || value == WorldIndex)
                {
                    return;
                }

                if (value == 3)
                {
                    WorldChosen?.Invoke(true, _settings.WorldLiteMode, _settings.WorldLiteMode && _settings.WorldUltraLite);
                }
                else
                {
                    WorldChosen?.Invoke(false, value > 0, value == 2);
                }

                RefreshWorld();
            }
        }

        public string WorldHelp => WorldIndex switch
        {
            3 => "Less than half the memory in a busy region. To change it later: View > HUD-only world view.",
            2 => "Like lite, and the world is drawn in turns: things at the edge may arrive a moment late. To change it later: View > Ultra-lite mode.",
            1 => "Shorter draw distance, simpler avatars. To change it later: View > Lite mode.",
            _ => string.Empty,
        };

        public bool HasWorldHelp => WorldHelp.Length > 0;

        /// <summary>Applies "HUDs only", "lite" and "ultra-lite".</summary>
        internal Action<bool, bool, bool>? WorldChosen { get; init; }

        /// <summary>After one of them was changed in the menu or the settings.</summary>
        internal void RefreshWorld()
        {
            OnPropertyChanged(nameof(WorldIndex));
            OnPropertyChanged(nameof(WorldHelp));
            OnPropertyChanged(nameof(HasWorldHelp));
        }

        /// <summary>The names of the saved accounts, the last used first.</summary>
        public ObservableCollection<string> SavedAccounts { get; } = [];

        public bool HasSavedAccounts => SavedAccounts.Count > 0;

        /// <summary>Choosing a saved account fills in its name and password.</summary>
        public int SavedAccountIndex
        {
            get => _savedAccountIndex;
            set
            {
                if (SetProperty(ref _savedAccountIndex, value) == false || value < 0 || value >= _settings.SavedAccounts.Count)
                {
                    return;
                }

                var account = _settings.SavedAccounts[value];
                AccountName = account.Name;
                Password = CredentialProtector.Unprotect(account.ProtectedPassword) ?? string.Empty;
                RememberAccount = true;
                RememberPassword = Password.Length > 0;
                RequestFocus();
            }
        }

        /// <summary>Signs in to a saved account as a shortcut asks (<see cref="StartArguments"/>), or fills in its name when there is no password.</summary>
        public void SignInTo(string name, string? place)
        {
            var account = _settings.SavedAccounts.Find(saved => SavedAccount.IsSame(saved.Name, name));
            AccountName = account?.Name ?? name;
            Password = CredentialProtector.Unprotect(account?.ProtectedPassword) ?? string.Empty;
            RememberAccount |= account is not null;
            RememberPassword = Password.Length > 0;
            RefreshSavedAccounts();
            if (place is not null)
            {
                StartOnceAt(place);
            }

            DiagnosticsHub.Record("start-arguments", "Account from the shortcut.", new { isSaved = account is not null, hasPassword = Password.Length > 0, place });
            if (Password.Length > 0 && ConnectCommand.CanExecute(null))
            {
                ConnectCommand.Execute(null);
                return;
            }

            ShowError(account is null ? "This account is not saved here. Enter its password." : "The password of this account is not saved. Enter it.");
            RequestFocus();
        }

        /// <summary>Whether signing in to a saved account needs nothing more to be typed.</summary>
        public bool HasPasswordOf(string name) =>
            CredentialProtector.IsAvailable && _settings.SavedAccounts.Find(saved => SavedAccount.IsSame(saved.Name, name))?.ProtectedPassword is not null;

        /// <summary>Puts an account into the form without its password, to type it; an empty name for one that is not saved.</summary>
        public void BeginTyping(string name)
        {
            AccountName = name;
            Password = string.Empty;
            ErrorMessage = string.Empty;
            RefreshSavedAccounts();
        }

        /// <summary>The account of the form, when a shortcut could sign in to it.</summary>
        public string? ShortcutAccount =>
            _settings.SavedAccounts.Find(saved => saved.ProtectedPassword is not null && SavedAccount.IsSame(saved.Name, _accountName))?.Name;

        public bool CanMakeShortcut => AccountShortcut.IsAvailable && ShortcutAccount is not null;

        /// <summary>Reads the saved accounts again, after a sign-in or after one was forgotten.</summary>
        public void RefreshSavedAccounts()
        {
            SavedAccounts.Clear();
            foreach (var account in _settings.SavedAccounts)
            {
                SavedAccounts.Add(account.Name);
            }

            // Set without filling in the form: the user may be typing
            _savedAccountIndex = _settings.SavedAccounts.FindIndex(account => SavedAccount.IsSame(account.Name, _accountName));
            OnPropertyChanged(nameof(SavedAccountIndex));
            OnPropertyChanged(nameof(HasSavedAccounts));
            OnPropertyChanged(nameof(CanMakeShortcut));
        }

        public string AccountName
        {
            get => _accountName;
            set
            {
                if (SetProperty(ref _accountName, value))
                {
                    OnPropertyChanged(nameof(CanMakeShortcut));
                    ConnectCommand.RaiseCanExecuteChanged();
                    ErrorMessage = string.Empty;
                }
            }
        }

        public string Password
        {
            get => _password;
            set
            {
                if (SetProperty(ref _password, value))
                {
                    ConnectCommand.RaiseCanExecuteChanged();
                    ErrorMessage = string.Empty;
                }
            }
        }

        public string StartLocation
        {
            get => _startLocation;
            set
            {
                if (SetProperty(ref _startLocation, value))
                {
                    ErrorMessage = string.Empty;
                }
            }
        }

        /// <summary>A place to start at this time only: it is not remembered for the next sign-in.</summary>
        public void StartOnceAt(string place)
        {
            _startOnce = place;
            StartLocation = place;
        }

        /// <summary>The favourite and the lately visited places of the account in the form.</summary>
        public (IReadOnlyList<StartPlace> Favorites, IReadOnlyList<StartPlace> Recent) FindStartPlaces()
        {
            if (string.IsNullOrWhiteSpace(AccountName))
            {
                return ([], []);
            }

            var directory = StartPlaces.Directory(AccountName);
            return (StartPlaces.LoadFavorites(directory), StartPlaces.LoadRecent(directory));
        }

        public bool IsStartOnce => _startOnce is not null && StartLocation.Trim() == _startOnce;

        public bool RememberAccount
        {
            get => _rememberAccount;
            set
            {
                if (SetProperty(ref _rememberAccount, value) && !value)
                {
                    RememberPassword = false;
                }
            }
        }

        public bool RememberPassword
        {
            get => _rememberPassword;
            set
            {
                if (SetProperty(ref _rememberPassword, value))
                {
                    ConnectCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanRememberPassword => CredentialProtector.IsAvailable;

        public string RememberPasswordHelp => CredentialProtector.IsAvailable == false
            ? "Saving the password is not available on this platform."
            : OperatingSystem.IsWindows()
                ? "The password is encrypted with Windows Data Protection for your user account."
                : "The password is encrypted with a key that never leaves this device.";

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsIdle));
                    ConnectCommand.RaiseCanExecuteChanged();
                    CancelCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsIdle => !IsBusy;

        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set
            {
                if (SetProperty(ref _errorMessage, value))
                {
                    IsWrongPassword = false;
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        /// <summary>The grid does not know this name with this password (reason "key"): no use to try the same again.</summary>
        public bool IsWrongPassword
        {
            get => _isWrongPassword;
            private set => SetProperty(ref _isWrongPassword, value);
        }

        public bool CanConnect => !IsBusy
            && !string.IsNullOrWhiteSpace(AccountName)
            && !string.IsNullOrEmpty(Password);

        public AsyncRelayCommand ConnectCommand { get; }
        public RelayCommand CancelCommand { get; }

        /// <summary>Set by the main view model; performs the actual connection.</summary>
        public Func<LoginRequest, Task>? ConnectRequested { get; set; }

        public Action? CancelRequested { get; set; }

        /// <summary>Called when the form becomes visible so focus can move to the first field.</summary>
        public event EventHandler? FocusRequested;

        public void RequestFocus()
        {
            FocusRequested?.Invoke(this, EventArgs.Empty);
        }

        public void BeginConnecting()
        {
            IsBusy = true;
            ErrorMessage = string.Empty;
            StatusText = "Contacting the grid…";
        }

        public void ReportStage(string status)
        {
            StatusText = status;
        }

        public void EndConnecting()
        {
            IsBusy = false;
            StatusText = string.Empty;
        }

        public void ShowError(string message)
        {
            IsBusy = false;
            StatusText = string.Empty;
            ErrorMessage = message;
        }

        public void ClearSecret()
        {
            Password = string.Empty;
        }

        /// <summary>Set by the main view model; removes everything kept about an account.</summary>
        public Action<string>? ForgetAccountRequested { get; set; }

        /// <summary>Forgets the chosen saved account and empties the form.</summary>
        public void ForgetSavedAccount()
        {
            if (SavedAccountIndex < 0 || SavedAccountIndex >= SavedAccounts.Count)
            {
                return;
            }

            ForgetAccount(SavedAccounts[SavedAccountIndex]);
        }

        public void ForgetAccount(string name)
        {
            AccountName = string.Empty;
            Password = string.Empty;
            ForgetAccountRequested?.Invoke(name);
            RefreshSavedAccounts();
        }

        /// <summary>The account whose other session the user agreed to end, by signing in after the warning.</summary>
        private string? _endsSessionOf;

        /// <summary>Whether another window of the viewer is signed in to an account; replaced in tests.</summary>
        internal Func<string, bool> IsOpenElsewhere { get; set; } = static account => OperatingSystem.IsWindows() && SignedInAccount.IsOpen(account);

        /// <summary>True when the user has to be told first that the grid will end the account's other session.</summary>
        private bool WarnsAboutOtherSession(string account)
        {
            var agreed = _endsSessionOf is { } warned && SavedAccount.IsSame(warned, account);
            _endsSessionOf = null;
            if (agreed || IsOpenElsewhere(account) == false)
            {
                return false;
            }

            _endsSessionOf = account;
            DiagnosticsHub.Record("sign-in", "The account is open in another window.");
            ShowError($"{account} is already signed in, in another window of this viewer. Connecting here ends that session. Press Connect again to do so.");
            return true;
        }

        private async Task ConnectAsync()
        {
            if (ConnectRequested is null)
            {
                ShowError("The viewer is not ready to connect.");
                return;
            }

            if (string.IsNullOrWhiteSpace(AccountName))
            {
                ShowError("Enter the Second Life account name, for example First Last.");
                return;
            }

            if (string.IsNullOrEmpty(Password))
            {
                ShowError("Enter the account password.");
                return;
            }

            if (WarnsAboutOtherSession(AccountName.Trim()))
            {
                return;
            }

            BeginConnecting();
            try
            {
                await ConnectRequested(new LoginRequest(AccountName.Trim(), Password, StartLocation.Trim()));
            }
            finally
            {
                EndConnecting();
            }
        }

        private void OnConnectionError(Exception exception)
        {
            ShowError(ErrorText.Describe(exception));
            IsWrongPassword = (exception as GridException ?? exception.InnerException as GridException)?.LoginReason == "key";
        }
    }
}

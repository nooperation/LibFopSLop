using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    public sealed record LoginRequest(string AccountName, string Password, string StartLocation);

    /// <summary>State and validation for the sign-in form.</summary>
    public sealed class LoginViewModel : ObservableObject
    {
        private readonly ViewerSettings _settings;
        private string _accountName;
        private string _password = string.Empty;
        private string _startLocation;
        private bool _rememberAccount;
        private bool _rememberPassword;
        private bool _isBusy;
        private string _statusText = string.Empty;
        private string _errorMessage = string.Empty;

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

            ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => CanConnect, OnConnectionError);
            CancelCommand = new RelayCommand(() => CancelRequested?.Invoke(), () => IsBusy);
        }

        public string AccountName
        {
            get => _accountName;
            set
            {
                if (SetProperty(ref _accountName, value))
                {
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

        public string RememberPasswordHelp => CredentialProtector.IsAvailable
            ? "The password is encrypted with Windows Data Protection for your user account."
            : "Saving the password is not available on this platform.";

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
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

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
        }
    }
}

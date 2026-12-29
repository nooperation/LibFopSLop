using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The fixed port and the SOCKS proxy (panel_preferences_setup.xml, floater_preferences_proxy.xml).</summary>
    public sealed partial class PreferencesViewModel
    {
        private bool _connectionPortEnabled;
        private decimal? _connectionPort;
        private bool _socksProxyEnabled;
        private string _socksProxyHost = string.Empty;
        private decimal? _socksProxyPort;
        private string _socksProxyUserName = string.Empty;
        private string _socksProxyPassword = string.Empty;
        private bool _socksProxyForWeb;
        private string _socksProxyStatus = string.Empty;
        private bool _isTestingProxy;

        public bool ConnectionPortEnabled { get => _connectionPortEnabled; set => SetProperty(ref _connectionPortEnabled, value); }
        public decimal? ConnectionPort { get => _connectionPort; set => SetProperty(ref _connectionPort, value); }
        public bool SocksProxyEnabled { get => _socksProxyEnabled; set => SetProperty(ref _socksProxyEnabled, value); }
        public string SocksProxyHost { get => _socksProxyHost; set => SetProperty(ref _socksProxyHost, value ?? string.Empty); }
        public decimal? SocksProxyPort { get => _socksProxyPort; set => SetProperty(ref _socksProxyPort, value); }
        public string SocksProxyUserName { get => _socksProxyUserName; set => SetProperty(ref _socksProxyUserName, value ?? string.Empty); }
        public string SocksProxyPassword { get => _socksProxyPassword; set => SetProperty(ref _socksProxyPassword, value ?? string.Empty); }
        public bool SocksProxyForWeb { get => _socksProxyForWeb; set => SetProperty(ref _socksProxyForWeb, value); }
        public string SocksProxyStatus { get => _socksProxyStatus; private set => SetProperty(ref _socksProxyStatus, value); }
        public bool CanTestProxy => _isTestingProxy == false;

        /// <summary>Asks the proxy to pass on UDP, as a sign-in does.</summary>
        public async Task TestProxyAsync()
        {
            if (_isTestingProxy)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(SocksProxyHost))
            {
                SocksProxyStatus = "Enter the address of the proxy.";
                return;
            }

            _isTestingProxy = true;
            OnPropertyChanged(nameof(CanTestProxy));
            SocksProxyStatus = "Asking the proxy…";
            try
            {
                using var relay = await SocksRelay.ConnectAsync(
                    new SocksProxy(SocksProxyHost.Trim(), PortOrUsual(), SocksProxyUserName, SocksProxyPassword),
                    CancellationToken.None).ConfigureAwait(true);
                SocksProxyStatus = "The proxy answers and passes on the traffic of Second Life.";
            }
            catch (GridException exception)
            {
                SocksProxyStatus = $"The proxy cannot be used. {exception.ServerMessage}";
            }
            finally
            {
                _isTestingProxy = false;
                OnPropertyChanged(nameof(CanTestProxy));
            }
        }

        private int PortOrUsual() => (int)(SocksProxyPort ?? ViewerSettings.UsualSocksPort);

        private void LoadProxy(ViewerSettings settings)
        {
            _connectionPortEnabled = settings.ConnectionPortEnabled;
            _connectionPort = settings.ConnectionPort;
            _socksProxyEnabled = settings.SocksProxyEnabled;
            _socksProxyHost = settings.SocksProxyHost;
            _socksProxyPort = settings.SocksProxyPort;
            _socksProxyUserName = settings.SocksProxyUserName;
            _socksProxyPassword = CredentialProtector.Unprotect(settings.ProtectedSocksProxyPassword) ?? string.Empty;
            _socksProxyForWeb = settings.SocksProxyForWeb;
        }

        private void ApplyProxy(ViewerSettings settings)
        {
            settings.ConnectionPortEnabled = ConnectionPortEnabled;
            settings.ConnectionPort = Math.Clamp((int)(ConnectionPort ?? ViewerSettings.UsualConnectionPort), 1024, 65535);
            settings.SocksProxyEnabled = SocksProxyEnabled;
            settings.SocksProxyHost = SocksProxyHost.Trim();
            settings.SocksProxyPort = Math.Clamp(PortOrUsual(), 1, 65535);
            settings.SocksProxyUserName = SocksProxyUserName;
            settings.ProtectedSocksProxyPassword = SocksProxyPassword.Length == 0 ? null : CredentialProtector.Protect(SocksProxyPassword);
            settings.SocksProxyForWeb = SocksProxyForWeb;
        }
    }
}

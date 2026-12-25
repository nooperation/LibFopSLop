using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Udp;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The Viewing and Storage preferences: mouselook, view angle, name tag contents, disk space.</summary>
    public sealed partial class MainViewModel
    {
        public bool ShowBodyInMouselook => _settings.MouselookShowBody;

        public double WorldHudSize => _settings.WorldHudSize;

        public int WorldParticleLimit => _settings.WorldParticleLimit;

        public bool EditCameraMovement => _settings.EditCameraMovement;

        public bool AppearanceCameraMovement => _settings.AppearanceCameraMovement;

        public bool WorldHidePlants => _settings.WorldHidePlants;

        public bool WorldLessMotion
        {
            get => _settings.WorldLessMotion;
            set
            {
                if (_settings.WorldLessMotion == value)
                {
                    return;
                }

                _settings.WorldLessMotion = value;
                _settings.Save();
                OnPropertyChanged();
            }
        }

        public double FloatingTextDistance => _settings.FloatingTextDistance;

        /// <summary>Holding Jump takes off (AutomaticFly).</summary>
        public bool JumpTakesOff => _settings.JumpTakesOff;

        public bool LetterKeysStartChat => _settings.LetterKeysStartChat;

        public bool ArrowKeysAlwaysMove => _settings.ArrowKeysAlwaysMove;

        private void ApplyViewingPreferences()
        {
            RenderCamera.FollowDistanceScale = (float)_settings.CameraDistanceScale;
            RenderCamera.SetUsualFieldOfView((float)(_settings.ViewAngle * Math.PI / 180));
            _worldTextureAssets.SetDiskCacheLimit(DiskSpace.TextureBytes(_settings.DiskCacheMegabytes));
            _session.DownloadCacheBytes = DiskSpace.DownloadBytes(_settings.DiskCacheMegabytes);
            ApplyProxy();
            ApplyTranslation();
            _ = SendScriptLanguageAsync();
            OnPropertyChanged(nameof(ShowBodyInMouselook));
            OnPropertyChanged(nameof(WorldHudSize));
            OnPropertyChanged(nameof(WorldParticleLimit));
            OnPropertyChanged(nameof(WorldHidePlants));
            OnPropertyChanged(nameof(FloatingTextDistance));
            RefreshNameTagDirectory();
        }

        /// <summary>Says so when the fixed port was taken: a firewall set up for it may now be in the way.</summary>
        private void NoteOtherPort()
        {
            if (Client is { LocalUdpPort: > 0 } client && _session.LocalPort is > 0 and var wanted && client.LocalUdpPort != wanted)
            {
                AddSystemNotice($"Port {wanted} is used by another program, so port {client.LocalUdpPort} is used until the next sign-in.");
            }
        }

        private void ApplyProxy()
        {
            var proxy = _settings is { SocksProxyEnabled: true, SocksProxyHost.Length: > 0 }
                ? new SocksProxy(
                    _settings.SocksProxyHost,
                    _settings.SocksProxyPort,
                    _settings.SocksProxyUserName,
                    CredentialProtector.Unprotect(_settings.ProtectedSocksProxyPassword) ?? string.Empty)
                : null;
            _session.Proxy = proxy;
            _session.LocalPort = _settings.ConnectionPortEnabled ? _settings.ConnectionPort : 0;
            NetworkProxy.Use(_settings.SocksProxyForWeb ? proxy : null);
        }

        /// <summary>
        /// The angle the Zoom shortcuts left is the new usual one (LLZoomer stores CameraAngle). Not under an RLV limit:
        /// that angle is a script's choice.
        /// </summary>
        public void RememberViewAngle()
        {
            var limits = RenderCamera.RlvLimits;
            if (limits.FieldOfViewMin is not null || limits.FieldOfViewMax is not null)
            {
                return;
            }

            _settings.ViewAngle = Math.Clamp(Math.Round(RenderCamera.FieldOfView * 180 / Math.PI, 1), 10, 170);
            _settings.Save();
        }

        /// <summary>Bytes of downloads and of what was made from them. Lists every file: seconds with a full cache.</summary>
        public Task<(long Downloads, long Decoded)> MeasureDiskCachesAsync() => Task.Run(() =>
            (DiskCacheFolder.Measure(DownloadDirectory, DownloadPattern), _worldTextureAssets.MeasureDiskCache() + _worldGeometryAssets.MeasureDiskCache()));

        private const string DownloadPattern = "*.asset";

        private static string DownloadDirectory => Path.Combine(SlSessionService.AssetCacheDirectory, "v1");

        /// <summary>Deletes both and returns the bytes freed. What is on screen stays; the rest is fetched again when seen.</summary>
        public async Task<long> ClearDiskCachesAsync()
        {
            var freed = await Task.Run(() => DiskCacheFolder.Measure(DownloadDirectory, DownloadPattern)).ConfigureAwait(true);
            if (_session.Client is { AssetCache.Enabled: true } client)
            {
                // The running session keeps count of its files
                await client.ClearAssetCacheAsync(_sessionLifetime.Token).ConfigureAwait(true);
                freed -= await Task.Run(() => DiskCacheFolder.Measure(DownloadDirectory, DownloadPattern)).ConfigureAwait(true);
            }
            else
            {
                freed = await Task.Run(() => DiskCacheFolder.Clear(DownloadDirectory, DownloadPattern)).ConfigureAwait(true);
            }

            freed += await Task.Run(() => _worldTextureAssets.ClearDiskCache() + _worldGeometryAssets.ClearDiskCache()).ConfigureAwait(true);
            DiagnosticsHub.Record("disk-cache", "Disk caches cleared.", new { freed });
            return freed;
        }
    }
}

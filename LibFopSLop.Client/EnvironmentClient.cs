using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class EnvironmentClient
    {
        private readonly SecondLifeClient _client;

        internal EnvironmentClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Reads the region's environment document through the ExtEnvironment capability.</summary>
        public Task<EnvironmentSettings> GetRegionAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionEnvironmentAsync(cancellationToken);
        }

        /// <summary>Reads one parcel's environment document, which may inherit from the region.</summary>
        public Task<EnvironmentSettings> GetParcelAsync(int parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(parcelId);
            return _client.GetConnectedSession().GetParcelEnvironmentAsync(parcelId, cancellationToken);
        }

        /// <summary>
        /// Reads the legacy EnvironmentSettings fallback used when ExtEnvironment is absent. Null means the viewer
        /// would use its default day; subscribe to LegacyEnvironmentFallbackEvent for the reason.
        /// </summary>
        public Task<GridHttp.LegacyEnvironmentSettings?> GetLegacyAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetLegacyEnvironmentAsync(cancellationToken);
        }

        /// <summary>
        /// Writes region environment settings (or one track via <paramref name="trackNo"/>). This changes shared
        /// region state; estate-manager or godlike rights are required by the grid.
        /// </summary>
        public Task<EnvironmentUpdateResult> UpdateRegionAsync(GridHttp.EnvironmentUpdate update, int? trackNo = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(update);
            return _client.GetConnectedSession().UpdateEnvironmentAsync(null, trackNo, update, cancellationToken);
        }

        /// <summary>Writes one parcel's environment settings (or one track). This changes shared parcel state.</summary>
        public Task<EnvironmentUpdateResult> UpdateParcelAsync(int parcelId, GridHttp.EnvironmentUpdate update, int? trackNo = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(parcelId);
            ArgumentNullException.ThrowIfNull(update);
            return _client.GetConnectedSession().UpdateEnvironmentAsync(parcelId, trackNo, update, cancellationToken);
        }

        /// <summary>Resets region environment settings (or one track) to the server default. This changes shared region state.</summary>
        public Task<EnvironmentUpdateResult> ResetRegionAsync(int? trackNo = null, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().ResetEnvironmentAsync(null, trackNo, cancellationToken);
        }

        /// <summary>Resets one parcel's environment (or one track). This changes shared parcel state.</summary>
        public Task<EnvironmentUpdateResult> ResetParcelAsync(int parcelId, int? trackNo = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(parcelId);
            return _client.GetConnectedSession().ResetEnvironmentAsync(parcelId, trackNo, cancellationToken);
        }
    }
}

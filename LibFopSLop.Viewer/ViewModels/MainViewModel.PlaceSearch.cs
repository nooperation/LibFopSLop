using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>One search for regions and places together.</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Whether the resident chose to see adult places in Second Life.</summary>
        public bool MayFindAdultPlaces => _session.Client is { } client && IsConnected && client.Agent.PreferredContentAccess >= MaturityPreference.Adult;

        /// <summary>Only the ratings the resident wants to see. Fails only when neither search was answered.</summary>
        public async Task<IReadOnlyList<FoundPlace>> FindPlacesAsync(string wanted, bool withAdult, CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            var regions = client.Map.FindRegionsAsync(wanted, token);
            var places = wanted.Length < FoundPlace.ShortestText
                ? Task.FromResult<IReadOnlyList<DirectoryPlace>>([])
                : client.Directory.FindPlacesAsync(wanted, SearchChoices.RatingFlags(true, true, withAdult, client.Agent.PreferredContentAccess) | DirFindFlags.DwellSort, cancellationToken: token);
            try
            {
                await Task.WhenAll(regions, places).ConfigureAwait(true);
            }
            catch (Exception) when (token.IsCancellationRequested == false && (regions.IsCompletedSuccessfully || places.IsCompletedSuccessfully))
            {
                // One of the two is better than nothing
            }

            return FoundPlace.Join(wanted, regions.IsCompletedSuccessfully ? regions.Result : [], places.IsCompletedSuccessfully ? places.Result : []);
        }

        public Task<ParcelInfo> ReadPlaceAsync(Guid parcelId, CancellationToken token)
        {
            var client = _session.Client ?? throw new InvalidOperationException("Not connected.");
            return client.Parcels.RequestParcelInfoAsync(parcelId, token);
        }
    }
}

using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Writes the account language setting through UpdateAgentLanguage.</summary>
        public async Task SetAgentLanguageAsync(string language, bool languageIsPublic, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _services.CapabilitiesHttp!.SetAgentLanguageAsync(context.Grants, language, languageIsPublic, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
        }

        /// <summary>Sets home to a region position through the HomeLocation capability.</summary>
        public async Task<bool> SetHomeLocationAsync(System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var accepted = await _services.CapabilitiesHttp!.SetHomeLocationAsync(context.Grants, position, lookAt, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return accepted;
        }
        /// <summary>Writes the maximum maturity preference through UpdateAgentInformation and returns the server echo.</summary>
        public async Task<MaturityPreference> SetMaturityPreferenceAsync(MaturityPreference preference, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var confirmed = await _services.CapabilitiesHttp!.SetMaturityPreferenceAsync(context.Grants, preference, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return confirmed;
        }
    }
}
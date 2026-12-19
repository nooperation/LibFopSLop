using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>Keyword files for one region syntax id, fetched the way LLSyntaxDefCache does.</summary>
    public sealed record ScriptKeywordFiles(Guid SyntaxId, IReadOnlyDictionary<string, byte[]> Files, bool UsesDefinitionsCapability);

    internal sealed partial class ClientSession
    {
        /// <summary>Resolves the parcel id at a region position through the RemoteParcelRequest capability.</summary>
        public async Task<Guid> GetParcelIdAsync(Vector3 position, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var parcelId = await _services.CapabilitiesHttp!.GetParcelIdAsync(context.Grants, _regionId, position, _login?.RegionHandle, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return parcelId;
        }

        /// <summary>
        /// Resolves the parcel id at a position in any region (a landmark's place) through this region's
        /// RemoteParcelRequest: LLRemoteParcelInfoProcessor posts the target region id and handle, not ours.
        /// </summary>
        public async Task<Guid> GetRemoteParcelIdAsync(Guid regionId, ulong regionHandle, Vector3 position, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var parcelId = await _services.CapabilitiesHttp!.GetParcelIdAsync(context.Grants, regionId, position, regionHandle, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return parcelId;
        }

        /// <summary>Reads the LandResources answer for a parcel.</summary>
        public async Task<LandResourceDocuments> GetLandResourcesAsync(Guid parcelId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var documents = await _services.CapabilitiesHttp!.GetLandResourcesAsync(context.Grants, parcelId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return documents;
        }

        /// <summary>Fetches one of the absolute document URLs a capability returned.</summary>
        public async Task<LlsdXml.Value> GetAbsoluteDocumentAsync(Uri endpoint, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var document = await _services.CapabilitiesHttp!.GetAbsoluteDocumentAsync(endpoint, LlsdXml.MediaType, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return document;
        }

        /// <summary>Reads the mesh upload permission document.</summary>
        public async Task<MeshUploadPermission> GetMeshUploadPermissionAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var permission = await _services.CapabilitiesHttp!.GetMeshUploadPermissionAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return permission;
        }

        /// <summary>Reads the ScriptDefinitions documents, the viewer's preferred script-metadata source.</summary>
        public async Task<IReadOnlyDictionary<string, byte[]>> GetScriptDefinitionsAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var files = await _services.CapabilitiesHttp!.GetScriptDefinitionsAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return files;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, ScriptKeywordFiles> _scriptKeywords = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task<ScriptKeywordFiles>> _scriptKeywordFetches = new();

        /// <summary>
        /// Fetches the region's keyword files the way LLSyntaxDefCache does (llsyntaxid.cpp:99-180): nothing happens
        /// unless SimulatorFeatures reports LSLSyntaxId, ScriptDefinitions is preferred over LSLSyntax when granted, and
        /// a syntax id that was already fetched is never fetched again. A null answer means the region publishes no
        /// syntax id.
        /// </summary>
        public async Task<ScriptKeywordFiles?> GetScriptKeywordsAsync(CancellationToken token)
        {
            SimulatorFeatures features;
            try
            {
                features = await GetSimulatorFeaturesAsync(token).ConfigureAwait(false);
            }
            catch (GridException)
            {
                // Without SimulatorFeatures the viewer never schedules a keyword fetch either.
                return null;
            }

            if (features.LslSyntaxId is not { } syntaxId || syntaxId == Guid.Empty)
            {
                return null;
            }

            if (_scriptKeywords.TryGetValue(syntaxId, out var cached))
            {
                return cached;
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var useDefinitions = context.Grants.Contains("ScriptDefinitions");
            if (useDefinitions == false && context.Grants.Contains("LSLSyntax") == false)
            {
                return null;
            }

            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var fetch = _scriptKeywordFetches.GetOrAdd(syntaxId, id => FetchScriptKeywordsAsync(http, id, useDefinitions, context));
            ScriptKeywordFiles files;
            try
            {
                files = await fetch.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch
            {
                _scriptKeywordFetches.TryRemove(new KeyValuePair<Guid, Task<ScriptKeywordFiles>>(syntaxId, fetch));
                throw;
            }

            _scriptKeywordFetches.TryRemove(new KeyValuePair<Guid, Task<ScriptKeywordFiles>>(syntaxId, fetch));
            return files;
        }

        private async Task<ScriptKeywordFiles> FetchScriptKeywordsAsync(GridHttp http, Guid syntaxId, bool useDefinitions, RegionContext context)
        {
            IReadOnlyDictionary<string, byte[]> files;
            if (useDefinitions == true)
            {
                files = await http.GetScriptDefinitionsAsync(context.Grants, context.Token).ConfigureAwait(false);
            }
            else
            {
                var syntax = await http.GetLslSyntaxAsync(context.Grants, context.Token).ConfigureAwait(false);
                files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
                {
                    ["lsl_keywords.xml"] = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(syntax.Document)),
                };
            }

            var result = new ScriptKeywordFiles(syntaxId, files, useDefinitions);
            _scriptKeywords[syntaxId] = result;
            return result;
        }
        /// <summary>Reads the LSL keyword document.</summary>
        public async Task<LslSyntaxDocument> GetLslSyntaxAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var syntax = await _services.CapabilitiesHttp!.GetLslSyntaxAsync(context.Grants, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return syntax;
        }
    }
}

using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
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
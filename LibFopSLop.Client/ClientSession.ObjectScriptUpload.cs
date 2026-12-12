using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Compile answer for one task script. <see cref="State"/> is not read back automatically: the viewer applies the
    /// uploader's answer and reports compile state without querying script state (llpreviewscript.cpp:2620-2645).
    /// </summary>
    public sealed record ObjectScriptCompilationResult(Guid ObjectId, Guid ItemId, Guid AssetId, bool Compiled, IReadOnlyList<string> Errors, ObjectScriptState? State);
    public sealed record ObjectScriptCompilationEvent(ObjectScriptCompilationResult Result) : ClientEvent;
    public sealed record ObjectScriptUploadResponseEvent(Guid ObjectId, Guid ItemId, TaskScriptUploadResult Response) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectScriptCompilationResult> UploadObjectScriptAsync(Guid objectId, Guid itemId, byte[] source, bool running, CancellationToken token)
        {
            return UploadObjectScriptAsync(objectId, itemId, source, running, "mono", Guid.Empty, token);
        }

        /// <summary>
        /// Uploads task-script source with the editor's compile target and associated experience. The result carries the
        /// uploader's compile answer only; observe execution or call GetObjectScriptStateAsync for server state.
        /// </summary>
        public Task<ObjectScriptCompilationResult> UploadObjectScriptAsync(Guid objectId, Guid itemId, byte[] source, bool running, string target, Guid experience, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(source);
            return Objects.RunInventoryMutationAsync(objectId, "UploadScript", ct => UploadObjectScriptCoreAsync(objectId, itemId, source, running, target, experience, ct), token);
        }

        private async Task<ObjectScriptCompilationResult> UploadObjectScriptCoreAsync(Guid objectId, Guid itemId, byte[] source, bool running, string target, Guid experience, CancellationToken token)
        {
            await EnsureObjectScriptEditableAsync(objectId, itemId, token, sourceOnly: true).ConfigureAwait(false);
            // LLPreviewScript resolves UpdateScriptTask from the object's own region
            // (llpreviewscript.cpp:2688; the compile queue uses object->getRegion() as well).
            var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
            var uploaded = await WithObjectRegionCapabilityAsync(
                objectId,
                (grants, ct) => http.UploadTaskScriptAsync(grants, objectId, itemId, running, target, experience, source, ct),
                token,
                () => new ObjectException("ObjectScriptRegionCapabilitiesUnavailable", objectId)).ConfigureAwait(false);
            _events.TryWrite(new ObjectScriptUploadResponseEvent(objectId, itemId, uploaded));
            var result = new ObjectScriptCompilationResult(objectId, itemId, uploaded.AssetId, uploaded.Compiled, uploaded.Errors, null);
            _events.TryWrite(new ObjectScriptCompilationEvent(result));
            return result;
        }
    }
}

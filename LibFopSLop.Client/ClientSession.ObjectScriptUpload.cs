using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record ObjectScriptCompilationResult(Guid ObjectId, Guid ItemId, Guid AssetId, bool Compiled, IReadOnlyList<string> Errors, ObjectScriptState State);
    public sealed record ObjectScriptCompilationEvent(ObjectScriptCompilationResult Result) : ClientEvent;
    public sealed record ObjectScriptUploadResponseEvent(Guid ObjectId, Guid ItemId, TaskScriptUploadResult Response) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<ObjectScriptCompilationResult> UploadObjectScriptAsync(Guid objectId, Guid itemId, byte[] source, bool running, CancellationToken token)
        {
            return Objects.RunInventoryMutationAsync(objectId, "UploadScript", ct => UploadObjectScriptCoreAsync(objectId, itemId, source, running, ct), token);
        }

        private async Task<ObjectScriptCompilationResult> UploadObjectScriptCoreAsync(Guid objectId, Guid itemId, byte[] source, bool running, CancellationToken token)
        {
            await EnsureObjectScriptEditableAsync(objectId, itemId, token, sourceOnly: true).ConfigureAwait(false);
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var uploaded = await _services.CapabilitiesHttp!.UploadTaskScriptAsync(context.Grants, objectId, itemId, running, source, regionStop.Token).ConfigureAwait(false);
            _events.TryWrite(new ObjectScriptUploadResponseEvent(objectId, itemId, uploaded));
            if (uploaded.Compiled == false)
            {
                // Compiler rejection can leave the previous task asset and bytecode in place.
                var state = await GetObjectScriptStateAsync(objectId, itemId, regionStop.Token).ConfigureAwait(false);
                var rejected = new ObjectScriptCompilationResult(objectId, itemId, uploaded.AssetId, false, uploaded.Errors, state);
                _events.TryWrite(new ObjectScriptCompilationEvent(rejected));
                return rejected;
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
            try
            {
                while (true)
                {
                    var state = await GetObjectScriptStateAsync(objectId, itemId, stop.Token).ConfigureAwait(false);
                    if (state.Running == running && state.Mono == true)
                    {
                        var result = new ObjectScriptCompilationResult(objectId, itemId, uploaded.AssetId, uploaded.Compiled, uploaded.Errors, state);
                        _events.TryWrite(new ObjectScriptCompilationEvent(result));
                        return result;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
            {
                throw new ObjectException("ObjectScriptCompilationReadbackTimeout", objectId);
            }
        }
    }
}

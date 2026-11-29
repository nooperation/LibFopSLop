namespace LibFopSLop.Client
{
    /// <summary>
    /// Compile answer for one personal script. Storage is not read back automatically: the viewer applies the
    /// uploader's answer and reports compile state without fetching the source again (llpreviewscript.cpp:1978-2013).
    /// </summary>
    public sealed record PersonalScriptCompilationResult(Guid ItemId, Guid UploadedAssetId, bool Compiled, IReadOnlyList<string> Errors);
    public sealed record PersonalScriptCompilationEvent(PersonalScriptCompilationResult Result) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public Task<PersonalScriptCompilationResult> UploadPersonalScriptSourceAsync(Guid itemId, byte[] source, CancellationToken token)
        {
            return UploadPersonalScriptSourceAsync(itemId, source, "mono", token);
        }

        /// <summary>Uploads personal-script source with the editor's selected compile target.</summary>
        public async Task<PersonalScriptCompilationResult> UploadPersonalScriptSourceAsync(Guid itemId, byte[] source, string target, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(source);
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _ = await ReadOwnedPersonalScriptAsync(itemId, ct).ConfigureAwait(false);
                var uploaded = await _services.CapabilitiesHttp!.UploadPersonalScriptAsync(context.Grants, itemId, target, source, ct).ConfigureAwait(false);
                var result = new PersonalScriptCompilationResult(itemId, uploaded.AssetId, uploaded.Compiled, uploaded.Errors);
                _events.TryWrite(new PersonalScriptCompilationEvent(result));
                return result;
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}

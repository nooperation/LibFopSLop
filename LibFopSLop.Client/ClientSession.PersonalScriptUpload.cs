using System.Text;

namespace LibFopSLop.Client
{
    public sealed record PersonalScriptCompilationResult(Guid ItemId, Guid UploadedAssetId, bool Compiled, IReadOnlyList<string> Errors, Guid StoredAssetId, bool SourceStored);
    public sealed record PersonalScriptCompilationEvent(PersonalScriptCompilationResult Result) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public async Task<PersonalScriptCompilationResult> UploadPersonalScriptSourceAsync(Guid itemId, byte[] source, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var ct = regionStop.Token;
            await _inventoryLifecycleGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var before = await ReadOwnedPersonalScriptAsync(itemId, ct).ConfigureAwait(false);
                var uploaded = await _services.CapabilitiesHttp!.UploadPersonalScriptAsync(context.Grants, itemId, source, ct).ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                var expected = Encoding.UTF8.GetString(source);
                try
                {
                    while (true)
                    {
                        var after = await ReadOwnedPersonalScriptAsync(itemId, stop.Token).ConfigureAwait(false);
                        if ((after with { AssetId = before.AssetId }) != before)
                        {
                            throw new InvalidOperationException("PersonalScriptMetadataPreservationUnconfirmed");
                        }
                        var stored = await GetPersonalScriptSourceAsync(itemId, stop.Token).ConfigureAwait(false);
                        var matches = stored.AssetId == uploaded.AssetId && stored.Source == expected;
                        if (uploaded.Compiled == false || matches == true)
                        {
                            var result = new PersonalScriptCompilationResult(itemId, uploaded.AssetId, uploaded.Compiled, uploaded.Errors, stored.AssetId, matches);
                            _events.TryWrite(new PersonalScriptCompilationEvent(result));
                            return result;
                        }
                        await Task.Delay(TimeSpan.FromMilliseconds(200), _services.Time, stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested == true && ct.IsCancellationRequested == false)
                {
                    throw new InvalidOperationException("PersonalScriptSourceReadbackTimeout");
                }
            }
            finally
            {
                _inventoryLifecycleGate.Release();
            }
        }
    }
}

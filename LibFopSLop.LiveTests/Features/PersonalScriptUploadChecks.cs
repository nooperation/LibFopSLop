using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PersonalScriptUploadChecks
    {
        public static Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            return TaskInventoryCopyChecks.RunAsync(owner, observer, objectId, token, async (item, ct) =>
            {
                using var events = owner.Subscribe<PersonalScriptCompilationEvent>();
                var source = $"// LibFopSLop personal script {Guid.NewGuid():N}\ndefault {{ state_entry() {{ }} }}\n";
                var uploaded = await owner.Inventory.UploadScriptAsync(item.Id, source, ct);
                if (uploaded.Compiled != true || uploaded.UploadedAssetId == Guid.Empty)
                {
                    throw new LiveCheckException("PersonalScriptCompileUnconfirmed");
                }
                await VerifyEventAsync(events, uploaded, ct);
                var stored = await owner.Inventory.GetScriptSourceAsync(item.Id, ct);
                if (stored.AssetId != uploaded.UploadedAssetId || stored.Source != source)
                {
                    throw new LiveCheckException("PersonalScriptExactSourceMismatch");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "personal-script-upload", code = "CompilationEventAndExactPersonalSourceConfirmed" }));
                const string InvalidSource = "default { state_entry() { undefined_libfopslop_function(); } }";
                var rejected = await owner.Inventory.UploadScriptAsync(item.Id, InvalidSource, ct);
                if (rejected.Compiled != false || rejected.Errors.Count == 0)
                {
                    throw new LiveCheckException("PersonalScriptCompilerRejectionUnconfirmed");
                }
                await VerifyEventAsync(events, rejected, ct);
                var afterRejection = await owner.Inventory.GetScriptSourceAsync(item.Id, ct);
                if (afterRejection.AssetId == rejected.UploadedAssetId && afterRejection.Source != InvalidSource)
                {
                    throw new LiveCheckException("PersonalScriptRejectionStoredStateMismatch");
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "personal-script-upload",
                    code = "CompilerRejectionAndActualStoredStateConfirmed",
                    storedUploadedAsset = afterRejection.AssetId == rejected.UploadedAssetId,
                    retainedPreviousAsset = afterRejection.AssetId == stored.AssetId,
                }));
                var restored = await owner.Inventory.UploadScriptAsync(item.Id, source, ct);
                if (restored.Compiled != true)
                {
                    throw new LiveCheckException("PersonalScriptValidSourceRestoreUnconfirmed");
                }
            });
        }

        private static async Task VerifyEventAsync(EventSubscription<PersonalScriptCompilationEvent> events, PersonalScriptCompilationResult expected, CancellationToken token)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
            await foreach (var item in events.ReadAllAsync(stop.Token))
            {
                if (item.Result == expected)
                {
                    return;
                }
            }
            throw new LiveCheckException("PersonalScriptCompilationEventUnconfirmed");
        }
    }
}

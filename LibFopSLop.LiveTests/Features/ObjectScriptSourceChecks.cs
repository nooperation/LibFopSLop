using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectScriptSourceChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, Guid objectId, CancellationToken token)
        {
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var marker = Guid.NewGuid().ToString("N");
            var padding = string.Concat(Enumerable.Repeat("// Free multi-packet source download verification padding.\n", 100));
            var expected = $"// LibFopSLop source roundtrip {marker}\n{padding}default {{ state_entry() {{ }} }}\n";
            var (compiled, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, itemId, expected, false, token);
            if (compiled.Compiled == false || compiledState.Running != false)
            {
                throw new LiveCheckException("ScriptSourceFixtureCompilationUnconfirmed");
            }

            var readback = await owner.Objects.GetScriptSourceAsync(objectId, itemId, token);
            if (readback.ObjectId != objectId || readback.ItemId != itemId || readback.AssetId != compiled.AssetId || readback.Source != expected || readback.PacketCount < 2)
            {
                throw new LiveCheckException("ScriptSourceRoundtripMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-script-source", code = "UploadedSourceAndAssetIdentityRoundtripConfirmed", packets = readback.PacketCount }));
        }
    }
}

using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the GetMetadata capability (llexperiencecache.cpp:571-620) on a real scripted object: create a
    /// script in the owned fixture cube, upload a plain LSL source with no experience functions, then ask the region
    /// for the script's associated experience. A plain script must resolve to no experience, and the answer must
    /// parse without an exception, which is the negative half of the capability's behavior. The lifecycle harness
    /// deletes the cube with the script inside.
    /// </summary>
    internal static class ScriptMetadataChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            _ = observer;

            var script = await owner.Objects.CreateScriptAsync(
                objectId,
                $"LibFopSLop metadata {Guid.NewGuid().ToString("N")[..6]}",
                "GetMetadata live probe",
                enabled: false,
                token);
            var itemId = script.Details.Item.Id;
            if (itemId == Guid.Empty)
            {
                throw new LiveCheckException("MetadataProbeScriptItemMissing");
            }

            await owner.Objects.UploadScriptAsync(
                objectId,
                itemId,
                "default\n{\n    state_entry()\n    {\n        llSay(0, \"metadata probe\");\n    }\n}\n",
                running: false,
                token);

            var experience = await owner.Objects.GetScriptExperienceAsync(objectId, itemId, token);
            if (experience is { } id && id != Guid.Empty)
            {
                throw new LiveCheckException("PlainScriptReportedAnExperience");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "script-metadata",
                code = "PlainScriptHasNoAssociatedExperience",
                objectId,
                itemId,
            }));
        }
    }
}

using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectOwnershipChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            var originalFlags = (uint)before.Flags;
            var originallyIncluded = (originalFlags & (1u << 15)) != 0;

            var included = await owner.Objects.SetIncludeInSearchAsync(objectId, true, token);
            if (((uint)included.Flags & (1u << 15)) == 0)
            {
                throw new LiveCheckException("IncludeInSearchOwnerReadbackMismatch");
            }

            var observerIncluded = await observer.Objects.GetStateAsync(objectId, token);
            if (((uint)observerIncluded.Flags & (1u << 15)) == 0)
            {
                throw new LiveCheckException("IncludeInSearchObserverReadbackMismatch");
            }

            var excluded = await owner.Objects.SetIncludeInSearchAsync(objectId, false, token);
            if (((uint)excluded.Flags & (1u << 15)) != 0)
            {
                throw new LiveCheckException("IncludeInSearchClearMismatch");
            }

            var restored = await owner.Objects.SetIncludeInSearchAsync(objectId, originallyIncluded, token);
            if ((((uint)restored.Flags & (1u << 15)) != 0) != originallyIncluded)
            {
                throw new LiveCheckException("OwnershipRestoreMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-ownership",
                code = "SearchFlagConfirmedByBothBotsAndRestored",
                objectId,
                originallyIncluded,
            }));
        }
    }
}

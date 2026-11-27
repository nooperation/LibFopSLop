using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectShapeParameterChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            var original = before.Shape ?? throw new LiveCheckException("ObjectShapeParametersUnavailable");
            var changed = original with { ProfileHollow = 2500, PathTwist = 30 };
            var confirmed = await owner.Objects.SetShapeParametersAsync(objectId, changed, token);
            if (confirmed.Shape != changed)
            {
                throw new LiveCheckException("ObjectShapeParametersOwnerReadbackMismatch");
            }

            var observed = await observer.Objects.GetStateAsync(objectId, token);
            if (observed.Shape != changed)
            {
                throw new LiveCheckException("ObjectShapeParametersObserverReadbackMismatch");
            }

            var restored = await owner.Objects.SetShapeParametersAsync(objectId, original, token);
            if (restored.Shape != original)
            {
                throw new LiveCheckException("ObjectShapeParametersRestoreMismatch");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-shape-parameters",
                code = "CustomHollowAndTwistConfirmedByBothBotsAndRestored",
                objectId,
                profileHollow = changed.ProfileHollow,
                pathTwist = changed.PathTwist,
            }));
        }
    }
}

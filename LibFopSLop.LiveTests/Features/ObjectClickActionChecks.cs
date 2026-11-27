using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectClickActionChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var baseline = await owner.Objects.GetStateAsync(objectId, token);
            var original = baseline.ClickAction ?? throw new LiveCheckException("ObjectClickActionUnavailable");
            foreach (var action in new[] { ObjectClickAction.Sit, ObjectClickAction.Open, ObjectClickAction.Disabled, ObjectClickAction.Ignore, original })
            {
                var changed = await owner.Objects.SetClickActionAsync(objectId, action, token);
                var seen = await observer.Objects.GetStateAsync(objectId, token);
                if (changed.ClickAction != action || seen.ClickAction != action)
                {
                    throw new LiveCheckException("ObserverClickActionMismatch");
                }
                if (seen.Position != baseline.Position || seen.Scale != baseline.Scale || seen.Rotation != baseline.Rotation || seen.Material != baseline.Material)
                {
                    throw new LiveCheckException("ClickActionGeometryPreservationUnconfirmed");
                }
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-click-action", code = "ObserverClickActionConfirmed", action = action.ToString() }));
            }
        }
    }
}

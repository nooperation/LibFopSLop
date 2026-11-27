using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectExtraParamChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetStateAsync(objectId, token);
            var originalLight = before.ExtraParams?.Light;
            var originalFlexible = before.ExtraParams?.Flexible;

            var light = new ObjectLight(220, 180, 120, 255, 6, 60, 1.25f);
            var lightConfirmed = await owner.Objects.SetLightAsync(objectId, light, token);
            if (lightConfirmed.ExtraParams?.Light != ToLight(light))
            {
                throw new LiveCheckException("ObjectLightOwnerReadbackMismatch");
            }

            var observerLight = await observer.Objects.GetStateAsync(objectId, token);
            if (observerLight.ExtraParams?.Light != ToLight(light))
            {
                throw new LiveCheckException("ObjectLightObserverReadbackMismatch");
            }

            var flexible = new ObjectFlexible(2, 1.5f, 0.4f, 1, Vector3.Zero);
            var flexibleConfirmed = await owner.Objects.SetFlexibleAsync(objectId, flexible, token);
            if (flexibleConfirmed.ExtraParams?.Flexible is not { } flexibleReadback
                || flexibleReadback.Tension != 2
                || flexibleReadback.AirFriction != 1.5f
                || MathF.Abs(flexibleReadback.Gravity - 0.4f) > 0.001f
                || flexibleReadback.WindSensitivity != 1)
            {
                throw new LiveCheckException("ObjectFlexibleOwnerReadbackMismatch");
            }

            var observerFlexible = await observer.Objects.GetStateAsync(objectId, token);
            if (observerFlexible.ExtraParams?.Flexible?.Tension != 2)
            {
                throw new LiveCheckException("ObjectFlexibleObserverReadbackMismatch");
            }

            var cleared = await owner.Objects.ClearLightAsync(objectId, token);
            if (cleared.ExtraParams?.Light is not null || cleared.ExtraParams?.Flexible is null)
            {
                throw new LiveCheckException("ObjectLightNotCleared");
            }

            if (originalLight is { } previousLight)
            {
                await owner.Objects.SetLightAsync(objectId, new ObjectLight(previousLight.Red, previousLight.Green, previousLight.Blue,
                    previousLight.Alpha, previousLight.Radius, previousLight.Cutoff, previousLight.Falloff), token);
            }

            var restored = await owner.Objects.ClearFlexibleAsync(objectId, token);
            if (restored.ExtraParams?.Flexible is not null)
            {
                throw new LiveCheckException("ObjectFlexibleNotCleared");
            }

            if (originalFlexible is { } previousFlexible)
            {
                await owner.Objects.SetFlexibleAsync(objectId, new ObjectFlexible(previousFlexible.Tension, previousFlexible.AirFriction,
                    previousFlexible.Gravity, previousFlexible.WindSensitivity, previousFlexible.UserForce, previousFlexible.SimulateLod), token);
            }

            var observerFinal = await observer.Objects.GetStateAsync(objectId, token);
            if (observerFinal.ExtraParams?.Flexible?.Tension != originalFlexible?.Tension
                || observerFinal.ExtraParams?.Light != originalLight)
            {
                throw new LiveCheckException("ObjectExtraParamsRestoreNotObserved");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-extra-params",
                code = "LightAndFlexibleConfirmedByBothBotsAndRestored",
                objectId,
                hadOriginalLight = originalLight is not null,
                hadOriginalFlexible = originalFlexible is not null,
                lightRadius = light.Radius,
                flexibleTension = flexible.Tension,
            }));
        }

        private static SimLightParams ToLight(ObjectLight light)
        {
            return new SimLightParams(light.Red, light.Green, light.Blue, light.Alpha, light.Radius, light.Cutoff, light.Falloff);
        }
    }
}

using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class SimAlertChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            // HealthMessage and ViewerFrozenMessage are pushed by the simulator when the value changes, and
            // MeanCollisionAlert needs physical contact or a scripted push, so a quiet run reports what arrived.
            // The simulator sends HealthMessage on region entry, before this check runs, so the cached value counts too.
            var healthAtLogin = owner.Regions.Health;
            using var health = owner.Subscribe<SimHealthEvent>();
            await using var healthReader = health.ReadAllAsync(token).GetAsyncEnumerator(token);
            var healthCode = "HealthNotObserved";
            float? healthValue = null;
            try
            {
                await healthReader.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), token);
                healthValue = healthReader.Current.Health;
                healthCode = "HealthObserved";
            }
            catch (TimeoutException)
            {
                if (healthAtLogin is { } initial)
                {
                    healthValue = initial;
                    healthCode = "HealthObservedAtLogin";
                }
                else
                {
                    healthCode = "HealthNotObserved";
                }
            }

            using var collisions = owner.Subscribe<CollisionAlertEvent>();
            await using var collisionReader = collisions.ReadAllAsync(token).GetAsyncEnumerator(token);
            var collisionCode = "CollisionNotObserved";
            var collisionCount = 0;
            try
            {
                await collisionReader.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3), token);
                collisionCount = collisionReader.Current.Collisions.Count;
                collisionCode = "CollisionObserved";
            }
            catch (TimeoutException)
            {
                collisionCode = "CollisionNotObserved";
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "sim-alerts",
                code = healthCode == "HealthNotObserved" ? "SimAlertNotObserved" : "SimAlertObserved",
                healthCode,
                healthValue,
                cachedHealth = owner.Regions.Health,
                frozen = owner.Regions.IsFrozen,
                collisionCode,
                collisionCount,
                observerRegion = observer.Regions.Current?.Name,
            }));
        }
    }
}

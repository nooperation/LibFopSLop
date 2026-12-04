using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class FlightMovementChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            await ReadPositionAsync(client, token);
            var ahern = RegionsClient.HandleFromGlobal(997 * 256.0, 1002 * 256.0);
            await client.Teleport.ToRegionAsync(ahern, new Vector3(128, 128, 60), Vector3.UnitY, token);
            await Task.Delay(TimeSpan.FromSeconds(3), token);

            var results = new List<object>();
            await client.Movement.SetFlyingAsync(true, token);
            await client.Movement.SetInputAsync(MovementControls.Up, token);
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            await client.Movement.SetInputAsync(MovementControls.None, token);
            await Task.Delay(TimeSpan.FromMilliseconds(600), token);
            var airStart = await ReadPositionAsync(client, token);
            var airForward = await MoveAndReadAsync(client, MovementControls.Forward, TimeSpan.FromSeconds(2), token);
            var airBackward = await MoveAndReadAsync(client, MovementControls.Backward, TimeSpan.FromSeconds(2), token);
            var airLeft = await MoveAndReadAsync(client, MovementControls.StrafeLeft, TimeSpan.FromSeconds(2), token);
            results.Add(new
            {
                kind = "flight-movement",
                code = "Air",
                start = Format(airStart),
                forward = Format(airForward),
                backward = Format(airBackward),
                left = Format(airLeft),
            });
            await client.Movement.SetFlyingAsync(false, token);

            foreach (var result in results)
            {
                Console.WriteLine(JsonSerializer.Serialize(result));
            }

            var airForwardDistance = Vector3.Distance(airStart, airForward);
            var airBackDistance = Vector3.Distance(airForward, airBackward);
            var airLeftDistance = Vector3.Distance(airBackward, airLeft);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "flight-movement",
                code = "Distances",
                airForward = airForwardDistance,
                airBackward = airBackDistance,
                airLeft = airLeftDistance,
            }));

            if (airForwardDistance < 0.5 || airBackDistance < 0.5)
            {
                throw new LiveCheckException("AirForwardBackwardDidNotMove");
            }
        }

        private static async Task<Vector3> MoveAndReadAsync(
            SecondLifeClient client,
            MovementControls controls,
            TimeSpan duration,
            CancellationToken token)
        {
            await client.Movement.SetInputAsync(controls, token);
            await Task.Delay(duration, token);
            await client.Movement.SetInputAsync(MovementControls.None, token);
            await Task.Delay(TimeSpan.FromMilliseconds(600), token);
            return await ReadPositionAsync(client, token);
        }

        private static async Task<Vector3> ReadPositionAsync(SecondLifeClient client, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (client.Avatar.Location is { } location)
                {
                    return location.Position;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            }
        }

        private static object Format(Vector3 position)
        {
            return new { X = MathF.Round(position.X, 3), Y = MathF.Round(position.Y, 3), Z = MathF.Round(position.Z, 3) };
        }
    }
}

using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class WalkToChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            var location = client.Avatar.Location ?? throw new LiveCheckException("WalkToLocationMissing");
            var originX = (double)(location.RegionHandle >> 32);
            var originY = (double)(location.RegionHandle & 0xFFFF_FFFF);
            var startX = location.Position.X;
            var direction = startX + 5 < 255 ? 5 : -5;
            var target = new Vector3(
                (float)(originX + location.Position.X + direction),
                (float)(originY + location.Position.Y),
                location.Position.Z);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                await client.Movement.WalkToAsync(target, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("WalkToDidNotReachTarget");
            }

            var arrived = client.Avatar.Location ?? throw new LiveCheckException("WalkToArrivalMissing");
            var travelled = Math.Abs(arrived.Position.X - startX);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "walk-to",
                code = "Arrived",
                start = FormattableString.Invariant($"{location.Position.X:0.0},{location.Position.Y:0.0},{location.Position.Z:0.0}"),
                arrived = FormattableString.Invariant($"{arrived.Position.X:0.0},{arrived.Position.Y:0.0},{arrived.Position.Z:0.0}"),
                travelled,
            }));

            if (travelled < 2)
            {
                throw new LiveCheckException("WalkToDidNotMove");
            }
        }
    }
}

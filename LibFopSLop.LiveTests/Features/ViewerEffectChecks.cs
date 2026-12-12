using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the ViewerEffect stream: one bot broadcasts a teleport POINT spiral at a global position
    /// and an inventory-give BEAM between the two avatars; the colocated peer must receive both rows with
    /// the packed type, source/target and geometry (llhudeffecttrail.cpp / llviewermessage.cpp).
    /// </summary>
    internal static class ViewerEffectChecks
    {
        public static async Task RunAsync(SecondLifeClient sender, SecondLifeClient observer, CancellationToken token)
        {
            var location = sender.Avatar.Location ?? throw new LiveCheckException("ViewerEffectSenderLocationMissing");
            var observerLocation = observer.Avatar.Location;
            if (observerLocation is null || observerLocation.RegionHandle != location.RegionHandle)
            {
                throw new LiveCheckException("ViewerEffectBotsNotColocated");
            }

            using var received = observer.Subscribe<ViewerEffectReceivedEvent>();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await using var reader = received.ReadAllAsync(deadline.Token).GetAsyncEnumerator(deadline.Token);

            var originX = (double)(location.RegionHandle >> 32);
            var originY = (double)(location.RegionHandle & 0xFFFF_FFFF);
            var pointRegionPosition = location.Position + new Vector3(2, 0, 0);
            var pointGlobal = new Vector3(
                (float)(originX + pointRegionPosition.X),
                (float)(originY + pointRegionPosition.Y),
                pointRegionPosition.Z);
            await sender.Effects.SendPointAsync(pointGlobal, 1f, new Vector4(1f, 0.75f, 0.25f, 1f), deadline.Token);
            var point = await WaitForAsync(reader, effect =>
                effect.Effect.Type == SimMessages.ViewerEffectPoint
                && effect.Effect.HasGlobalPosition
                && Math.Abs(effect.Effect.GlobalX - pointGlobal.X) < 1.0
                && Math.Abs(effect.Effect.GlobalY - pointGlobal.Y) < 1.0);
            if (Math.Abs(point.RegionPosition.X - pointRegionPosition.X) > 1.0
                || Math.Abs(point.RegionPosition.Y - pointRegionPosition.Y) > 1.0
                || point.RegionHandle != location.RegionHandle)
            {
                throw new LiveCheckException("ViewerEffectPointRegionPosition");
            }

            await sender.Effects.SendBeamAsync(sender.Avatar.Id, observer.Avatar.Id, 1f, Vector4.One, deadline.Token);
            var beam = await WaitForAsync(reader, effect =>
                effect.Effect.Type == SimMessages.ViewerEffectBeam
                && effect.Effect.SourceId == sender.Avatar.Id
                && effect.Effect.TargetId == observer.Avatar.Id);

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "viewer-effect",
                code = "PointAndBeamObserved",
                pointType = point.Effect.Type,
                pointDuration = point.Effect.Duration,
                pointRegionPosition = point.RegionPosition.ToString(),
                beamType = beam.Effect.Type,
                beamSource = beam.Effect.SourceId,
                beamTarget = beam.Effect.TargetId,
                beamDuration = beam.Effect.Duration,
            }));
        }

        private static async Task<ViewerEffectReceivedEvent> WaitForAsync(
            IAsyncEnumerator<ViewerEffectReceivedEvent> reader,
            Func<ViewerEffectReceivedEvent, bool> match)
        {
            try
            {
                while (await reader.MoveNextAsync() == true)
                {
                    if (match(reader.Current) == true)
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }

            throw new LiveCheckException("ViewerEffectNotObserved");
        }
    }
}

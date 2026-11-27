using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectSurfaceChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var before = await owner.Objects.GetPropertiesAsync(objectId, token);
            if (before.TextureIds.Count < 2)
            {
                throw new LiveCheckException("SurfaceTextureFacesUnavailable");
            }

            var first = new Guid("d2114404-dd59-4a4d-8e6c-49359e91bbf0");
            var second = new Guid("8dcd4a48-2d37-4909-9f78-f7a9eb4ef903");
            using var events = owner.Subscribe<ObjectSurfaceUpdatedEvent>();
            await SetAndVerifyAsync(owner, observer, objectId, 0, first, before.TextureIds.ToArray(), events, token);
            var afterFirst = await owner.Objects.GetPropertiesAsync(objectId, token);
            await SetAndVerifyAsync(owner, observer, objectId, 1, second, afterFirst.TextureIds.ToArray(), events, token);
            var afterSecond = await owner.Objects.GetPropertiesAsync(objectId, token);
            if (afterSecond.TextureIds[0] != first || afterSecond.TextureIds[1] != second)
            {
                throw new LiveCheckException("SurfaceTextureSecondEditLostFirstFace");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-surface",
                code = "FaceTextureEditsPreserveOtherFacesAndReadBackOnBothBots",
                objectId,
                faces = afterSecond.TextureIds.Count,
            }));
        }

        private static async Task SetAndVerifyAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, int face, Guid textureId,
            Guid[] expected, EventSubscription<ObjectSurfaceUpdatedEvent> events, CancellationToken token)
        {
            var surface = await owner.Objects.SetSurfaceTextureAsync(objectId, face, textureId, token);
            if (surface.ObjectId != objectId || surface.Face != face || surface.TextureId != textureId || surface.FaceCount != expected.Length)
            {
                throw new LiveCheckException("SurfaceTextureOwnerReadbackMismatch");
            }

            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token))
            {
                await using var reader = events.ReadAllAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                if (await reader.MoveNextAsync() != true || reader.Current.Surface != surface)
                {
                    throw new LiveCheckException("SurfaceTextureEventUnconfirmed");
                }
            }

            expected[face] = textureId;
            var observed = await observer.Objects.GetPropertiesAsync(objectId, token);
            if (observed.TextureIds.Count != expected.Length || observed.TextureIds.SequenceEqual(expected) == false)
            {
                throw new LiveCheckException("SurfaceTextureObserverReadbackMismatch");
            }
        }
    }
}

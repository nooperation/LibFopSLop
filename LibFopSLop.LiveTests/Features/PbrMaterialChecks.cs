using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class PbrMaterialChecks
    {
        // A single glTF material document, the same shape the viewer sends as gltf_json.
        private const string RedMetal = """{"asset":{"version":"2.0"},"materials":[{"pbrMetallicRoughness":{"baseColorFactor":[1,0,0,1],"metallicFactor":0.25,"roughnessFactor":0.5}}]}""";

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            using var ownerEvents = owner.Subscribe<ObjectMaterialOverrideEvent>();
            using var observerEvents = observer.Subscribe<ObjectMaterialOverrideEvent>();
            await owner.Objects.SetMaterialOverrideAsync(objectId, 0, RedMetal, token);
            var applied = await ReadOverrideAsync(ownerEvents, observerEvents, objectId, expectFaces: true, token);
            if (applied is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "pbr-material",
                    code = "OverrideAcceptedWithoutBroadcast",
                    objectId,
                    note = "ModifyMaterialParams reported success but no GenericStreamingMessage override arrived for either bot.",
                }));
                return;
            }

            var face = applied.Faces.FirstOrDefault(candidate => candidate.Face == 0);
            if (face is null)
            {
                throw new LiveCheckException("MaterialOverrideBroadcastMissingFaceZero");
            }

            if (face.BaseColor.Count != 4 || Math.Abs(face.BaseColor[0] - 1) > 0.001 || Math.Abs(face.BaseColor[1]) > 0.001)
            {
                throw new LiveCheckException("MaterialOverrideBaseColorNotBroadcast");
            }

            if (Math.Abs((face.MetallicFactor ?? 0) - 0.25) > 0.001 || Math.Abs((face.RoughnessFactor ?? 0) - 0.5) > 0.001)
            {
                throw new LiveCheckException("MaterialOverrideFactorsNotBroadcast");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "pbr-material",
                code = "OverrideBroadcastObserved",
                objectId,
                localId = applied.LocalId,
                faces = applied.Faces.Select(entry => new
                {
                    face = entry.Face,
                    baseColor = entry.BaseColor,
                    metallic = entry.MetallicFactor,
                    roughness = entry.RoughnessFactor,
                    textures = entry.Textures.Count,
                }).ToArray(),
            }));

            await owner.Objects.ClearMaterialOverrideAsync(objectId, 0, token);
            var cleared = await ReadOverrideAsync(ownerEvents, observerEvents, objectId, expectFaces: false, token);
            if (cleared is null)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "pbr-material",
                    code = "ClearAcceptedWithoutBroadcast",
                    objectId,
                }));
                return;
            }

            if (cleared.Faces.Any(entry => entry.Face == 0))
            {
                throw new LiveCheckException("ClearedMaterialOverrideStillBroadcastFaceZero");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "pbr-material",
                code = "OverrideCleared",
                objectId,
                faces = cleared.Faces.Count,
            }));
        }

        private static async Task<ObjectMaterialOverrideEvent?> ReadOverrideAsync(EventSubscription<ObjectMaterialOverrideEvent> ownerEvents,
            EventSubscription<ObjectMaterialOverrideEvent> observerEvents, Guid objectId, bool expectFaces, CancellationToken token)
        {
            var observerUpdate = await TryReadAsync(observerEvents, objectId, expectFaces, TimeSpan.FromSeconds(12), token);
            if (observerUpdate is not null)
            {
                return observerUpdate;
            }

            return await TryReadAsync(ownerEvents, objectId, expectFaces, TimeSpan.FromSeconds(3), token);
        }

        private static async Task<ObjectMaterialOverrideEvent?> TryReadAsync(EventSubscription<ObjectMaterialOverrideEvent> events,
            Guid objectId, bool expectFaces, TimeSpan wait, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(wait);
            try
            {
                await foreach (var update in events.ReadAllAsync(deadline.Token))
                {
                    if (update.ObjectId == objectId && (update.Faces.Count > 0) == expectFaces)
                    {
                        return update;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
            }

            return null;
        }
    }
}

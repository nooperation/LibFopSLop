using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the RenderMaterials capability on a live object: PUT a distinctive legacy bluff material on face 0
    /// (llmaterialmgr.cpp:894-990), wait for the simulator-assigned material id to appear in the object's texture
    /// entry, then read the definition back by id through the POST form from the second bot
    /// (llmaterialmgr.cpp:608-690). The face is cleared again and the lifecycle harness deletes the cube.
    /// </summary>
    internal static class RenderMaterialsChecks
    {
        // The public default plywood texture, used as both bluff maps; the grid does not validate map contents.
        private static readonly Guid Plywood = new("89556747-24cb-43ed-920b-47caed15465f");

        private static readonly LegacyMaterial ProbeMaterial = new(
            NormalMap: Plywood,
            NormalOffsetX: 0.25f,
            NormalOffsetY: -0.5f,
            NormalRepeatX: 1.5f,
            NormalRepeatY: 0.75f,
            NormalRotation: 0.1f,
            SpecularMap: Plywood,
            SpecularOffsetX: -0.25f,
            SpecularOffsetY: 0.5f,
            SpecularRepeatX: 2f,
            SpecularRepeatY: 0.5f,
            SpecularRotation: -0.2f,
            SpecularRed: 12,
            SpecularGreen: 34,
            SpecularBlue: 56,
            SpecularAlpha: 200,
            SpecularExponent: 77,
            EnvironmentIntensity: 8,
            DiffuseAlphaMode: 2,
            AlphaMaskCutoff: 128);

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var state = await owner.Objects.GetStateAsync(objectId, token);
            var current = await owner.Objects.GetSurfaceFaceAsync(objectId, 0, token);
            if (current.MaterialId != Guid.Empty)
            {
                throw new LiveCheckException("RenderMaterialsFixtureFaceAlreadyHasAMaterial");
            }

            try
            {
                await owner.Objects.SetLegacyFaceMaterialsAsync(
                    [new LegacyFaceMaterialUpdate(state.LocalId, 0, ProbeMaterial)], token);

                // The PUT carries no material id; the simulator stores the definition and stamps the hash it assigns
                // into the object's texture entry, which both clients receive through ObjectUpdate/ExtraParams.
                var ownerMaterialId = await WaitForMaterialAsync(owner, objectId, expect: true, token);
                var observerMaterialId = await WaitForMaterialAsync(observer, objectId, expect: true, token);
                if (observerMaterialId != ownerMaterialId)
                {
                    throw new LiveCheckException("RenderMaterialIdDiffersBetweenClients");
                }

                IReadOnlyDictionary<Guid, LegacyMaterial>? found = null;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    found = await observer.Objects.GetLegacyMaterialsAsync([ownerMaterialId], token);
                    if (found.TryGetValue(ownerMaterialId, out var definition))
                    {
                        if (MatchesProbe(definition) == false)
                        {
                            throw new LiveCheckException("RenderMaterialDefinitionMismatch");
                        }

                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "render-materials",
                            code = "ProbeMaterialRelayedToSecondBot",
                            materialId = ownerMaterialId,
                            normalMap = definition.NormalMap,
                            normalRepeat = $"{definition.NormalRepeatX},{definition.NormalRepeatY}",
                            specularColor = $"{definition.SpecularRed},{definition.SpecularGreen},{definition.SpecularBlue},{definition.SpecularAlpha}",
                            specularExponent = definition.SpecularExponent,
                            environmentIntensity = definition.EnvironmentIntensity,
                            diffuseAlphaMode = definition.DiffuseAlphaMode,
                            alphaMaskCutoff = definition.AlphaMaskCutoff,
                        }));
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                }

                if (found is null || found.ContainsKey(ownerMaterialId) == false)
                {
                    throw new LiveCheckException("RenderMaterialNotReturnedByPost");
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try
                {
                    await owner.Objects.SetLegacyFaceMaterialsAsync(
                        [new LegacyFaceMaterialUpdate(state.LocalId, 0, null)], cleanup.Token);
                    await WaitForMaterialAsync(owner, objectId, expect: false, cleanup.Token);
                    await WaitForMaterialAsync(observer, objectId, expect: false, cleanup.Token);
                }
                catch (Exception)
                {
                    // Best-effort restore; the lifecycle harness still deletes the cube.
                }
            }
        }

        private static async Task<Guid> WaitForMaterialAsync(SecondLifeClient client, Guid objectId, bool expect, CancellationToken token)
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    var face = await client.Objects.GetSurfaceFaceAsync(objectId, 0, token);
                    if ((face.MaterialId != Guid.Empty) == expect)
                    {
                        return face.MaterialId;
                    }
                }
                catch (ObjectException)
                {
                    // The observer may not have the texture entry yet on its first poll.
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
            }

            throw new LiveCheckException(expect ? "RenderMaterialIdNotApplied" : "RenderMaterialIdNotCleared");
        }

        private static bool MatchesProbe(LegacyMaterial definition)
        {
            const float Tolerance = 0.00011f;
            return definition.NormalMap == ProbeMaterial.NormalMap
                && definition.SpecularMap == ProbeMaterial.SpecularMap
                && Near(definition.NormalOffsetX, ProbeMaterial.NormalOffsetX)
                && Near(definition.NormalOffsetY, ProbeMaterial.NormalOffsetY)
                && Near(definition.NormalRepeatX, ProbeMaterial.NormalRepeatX)
                && Near(definition.NormalRepeatY, ProbeMaterial.NormalRepeatY)
                && Near(definition.NormalRotation, ProbeMaterial.NormalRotation)
                && Near(definition.SpecularOffsetX, ProbeMaterial.SpecularOffsetX)
                && Near(definition.SpecularOffsetY, ProbeMaterial.SpecularOffsetY)
                && Near(definition.SpecularRepeatX, ProbeMaterial.SpecularRepeatX)
                && Near(definition.SpecularRepeatY, ProbeMaterial.SpecularRepeatY)
                && Near(definition.SpecularRotation, ProbeMaterial.SpecularRotation)
                && definition.SpecularRed == ProbeMaterial.SpecularRed
                && definition.SpecularGreen == ProbeMaterial.SpecularGreen
                && definition.SpecularBlue == ProbeMaterial.SpecularBlue
                && definition.SpecularAlpha == ProbeMaterial.SpecularAlpha
                && definition.SpecularExponent == ProbeMaterial.SpecularExponent
                && definition.EnvironmentIntensity == ProbeMaterial.EnvironmentIntensity
                && definition.DiffuseAlphaMode == ProbeMaterial.DiffuseAlphaMode
                && definition.AlphaMaskCutoff == ProbeMaterial.AlphaMaskCutoff;

            bool Near(float actual, float expected)
            {
                return MathF.Abs(actual - expected) <= Tolerance;
            }
        }
    }
}

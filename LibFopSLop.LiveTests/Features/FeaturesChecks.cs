using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class FeaturesChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, CancellationToken token)
        {
            var ownerFeatures = await owner.Features.GetAsync(token);
            var observerFeatures = await observer.Features.GetAsync(token);
            if (ownerFeatures.MaxTextureResolution <= 0 || ownerFeatures.RenderMaterialsRequestsPerSecond < 1)
            {
                throw new LiveCheckException("SimulatorFeatureDefaultsInvalid");
            }

            if (observerFeatures.MaxTextureResolution != ownerFeatures.MaxTextureResolution
                || observerFeatures.MeshUploadEnabled != ownerFeatures.MeshUploadEnabled
                || observerFeatures.AvatarHoverHeightEnabled != ownerFeatures.AvatarHoverHeightEnabled)
            {
                throw new LiveCheckException("SimulatorFeaturesDifferBetweenBots");
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "simulator-features",
                code = "RegionFeatureDocumentParsedByBothBots",
                meshUpload = ownerFeatures.MeshUploadEnabled,
                bakesOnMesh = ownerFeatures.BakesOnMeshEnabled,
                dynamicPathfinding = ownerFeatures.DynamicPathfindingEnabled,
                avatarHoverHeight = ownerFeatures.AvatarHoverHeightEnabled,
                groupChatPostLinks = ownerFeatures.GroupChatPostLinksEnabled,
                gameControl = ownerFeatures.GameControlEnabled,
                pbrTerrain = ownerFeatures.PbrTerrainEnabled,
                gltf = ownerFeatures.GltfEnabled,
                maxTextureResolution = ownerFeatures.MaxTextureResolution,
                materialsPerSecond = ownerFeatures.RenderMaterialsRequestsPerSecond,
                maxMaterialsPerTransaction = ownerFeatures.MaxMaterialsPerTransaction,
                physicsShapeTypes = ownerFeatures.PhysicsShapeTypes,
                voiceServerType = ownerFeatures.VoiceServerType,
                lslSyntaxId = ownerFeatures.LslSyntaxId,
                luaScriptsEnabled = ownerFeatures.LuaScriptsEnabled,
                animatedObjectMaxTris = ownerFeatures.AnimatedObjectMaxTris,
            }));
        }
    }
}

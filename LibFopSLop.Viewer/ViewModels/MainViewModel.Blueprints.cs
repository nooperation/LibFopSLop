using System.Numerics;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Blueprints;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Saves the user's own objects to a file and builds them again (<see cref="BlueprintsClient"/>).</summary>
    public sealed partial class MainViewModel
    {
        /// <summary>Reads the objects. Throws <see cref="BlueprintException"/> with words for the user.</summary>
        public Task<BlueprintCapture> CaptureObjectsAsync(IReadOnlyList<Guid> rootIds, IProgress<BlueprintProgress>? progress = null, CancellationToken token = default)
        {
            var client = _session.Client ?? throw new BlueprintException("Sign in first.");
            return client.Blueprints.CaptureAsync(rootIds, MayCopyAssetId, progress, token);
        }

        /// <summary>What to tell the user after saving.</summary>
        public static string DescribeCapture(BlueprintCapture capture, string path)
        {
            var parts = new List<string> { $"Saved {CountOf(capture.Blueprint.Objects.Count, "object")} with {CountOf(capture.Blueprint.PartCount, "part")} to {path}." };
            if (capture.PartsWithContents > 0)
            {
                parts.Add($"Scripts and other contents of {CountOf(capture.PartsWithContents, "part")} are not in the file.");
            }

            if (capture.AssetsLeftOut > 0)
            {
                parts.Add($"{CountOf(capture.AssetsLeftOut, "texture or material", "textures or materials")} you have no full-permission copy of became blank.");
            }

            if (capture.PbrChangesLeftOut > 0)
            {
                parts.Add($"Changes on top of the PBR material of {CountOf(capture.PbrChangesLeftOut, "face")} are not in the file.");
            }

            return string.Join(' ', parts);
        }

        /// <summary>Where a new object of this size stands: on the ground the avatar stands on, a step in front.</summary>
        public Vector3? PlaceInFront(Vector3 size)
        {
            if (_session.Client is not { Avatar.Location: { } location } client)
            {
                return null;
            }

            var heading = client.Avatar.Heading;
            var yaw = MathF.Atan2(heading.Y, heading.X);
            var distance = 1.5f + (new Vector2(size.X, size.Y).Length() / 2);
            const float HalfAvatar = 0.95f;
            return location.Position + new Vector3(MathF.Cos(yaw) * distance, MathF.Sin(yaw) * distance, -HalfAvatar);
        }

        public async Task<IReadOnlyList<Guid>> BuildObjectsAsync(ObjectBlueprint blueprint, Vector3 place, IProgress<BlueprintProgress>? progress = null, CancellationToken token = default)
        {
            var client = _session.Client ?? throw new BlueprintException("Sign in first.");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _sessionLifetime.Token);
            try
            {
                var roots = await client.Blueprints.BuildAsync(blueprint, place, progress, linked.Token).ConfigureAwait(true);
                DiagnosticsHub.Record("blueprint", "Objects built from a file.", new { objects = roots.Count, parts = blueprint.PartCount, roots });
                return roots;
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("blueprint", "Building from a file stopped.", new { error = exception.Message, inner = exception.InnerException?.ToString() });
                throw;
            }
        }

        // The id of a texture is only shown to someone who has it with full permissions, as Copy Asset UUID does
        private bool MayCopyAssetId(Guid assetId)
        {
            const uint Full = (uint)(ObjectPermissionBits.Copy | ObjectPermissionBits.Modify | ObjectPermissionBits.Transfer);
            return InventoryCache.FindItems(InventorySource.Personal, item => item.AssetId == assetId && ((item.OwnerMask ?? 0) & Full) == Full).Count > 0
                || InventoryCache.FindItems(InventorySource.Library, item => item.AssetId == assetId).Count > 0;
        }

        /// <summary>Whether the id of a texture or material may be shown: it comes with every viewer, is a file on this computer, or is in the inventory with full permissions.</summary>
        public bool MayShowAssetId(Guid assetId)
            => assetId == Guid.Empty || BlueprintsClient.IsEveryonesAsset(assetId) || LocalTextureRegistry.Shared.IsLocal(assetId) || MayCopyAssetId(assetId);

        private static string CountOf(int count, string one, string? many = null) => count == 1 ? $"1 {one}" : $"{count} {many ?? one + "s"}";
    }
}

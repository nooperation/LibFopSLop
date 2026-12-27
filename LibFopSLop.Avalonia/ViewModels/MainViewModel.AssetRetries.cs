using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>At most this many a second; the asset services queue the downloads themselves.</summary>
    private const int MaximumAssetRetriesPerTick = 200;

    private readonly AssetRetries _assetRetries = new();

    internal AssetRetries AssetRetries => _assetRetries;

    private void RetryLostAssets(SecondLifeClient client)
    {
        foreach (var key in _assetRetries.TakeDue(MaximumAssetRetriesPerTick))
        {
            if (key.Kind == AssetRetryKind.SelfWearables)
            {
                if (_avatarAppearanceParameters.TryGetValue(key.Owner, out var parameters))
                {
                    _ = StartSelfWearableComposition(key.Owner, parameters);
                }
                else
                {
                    _assetRetries.Forget(key);
                }

                continue;
            }

            if (key.Kind == AssetRetryKind.TerrainMaterials)
            {
                _assetRetries.Forget(key);
                _ = LoadTerrainPbrMaterialsAsync(client, RenderScene.Capture().TerrainMaterial.LegacyTextureIds, _sessionLifetime.Token);
                continue;
            }

            if (RenderScene.TryGetObject(key.Owner, out var owner) == false || owner is null)
            {
                _assetRetries.Forget(key);
                continue;
            }

            switch (key.Kind)
            {
                // Too far away by now: asked for again when it comes near, like anything there
                case AssetRetryKind.Shape when owner.GeometryAssetId != key.Asset
                    || (owner.Geometry is null && (ShouldDeferLiteGeometry(owner) || DeferAssetsForFarAvatar(owner))):
                    _assetRetries.Forget(key);
                    if (owner.GeometryAssetId == key.Asset)
                    {
                        QueueRenderGeometry(client, owner);
                    }

                    break;
                case AssetRetryKind.Shape:
                    _ = LoadRenderGeometryAsync(
                        client,
                        owner,
                        RenderScene.CaptureVersion().Generation,
                        owner.AttachmentPoint != 0,
                        _sessionLifetime.Token);
                    break;
                case AssetRetryKind.PbrMaterial when owner.FaceMaterials.Any(material => material.PbrMaterialId == key.Asset):
                    _ = LoadRenderPbrMaterialAsync(client, key.Owner, key.Asset, _sessionLifetime.Token);
                    break;
                case AssetRetryKind.LegacyMaterial when owner.FaceMaterials.Any(material => material.LegacyMaterialId == key.Asset):
                    _ = LoadRenderMaterialAsync(client, key.Owner, key.Asset, _sessionLifetime.Token);
                    break;
                default:
                    _assetRetries.Forget(key);
                    break;
            }
        }
    }

    /// <summary>The simulator is heard again: what failed meanwhile need not sit out its pause.</summary>
    private void RetryAfterSilence()
    {
        _assetRetries.StartOver();
        _worldTextureAssets.RetryFailuresSoon();
        _textureRetryTimestamps.Clear();
        // The ground is loaded once at arrival; its materials keep a failure for 30 s
        if (RenderScene.Capture().TerrainMaterial.PbrMaterials.Any(static material => material is not null) == false)
        {
            _assetRetries.Schedule(new AssetRetryKey(AssetRetryKind.TerrainMaterials, Guid.Empty, Guid.Empty), TimeSpan.FromSeconds(35));
        }
    }
}

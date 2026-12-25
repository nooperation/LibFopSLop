using System;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Rlv;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The scripted camera and screen effects of RLV: offsets, focus, mode, overlay, spheres, one world texture.</summary>
    public partial class MainViewModel
    {
        private const float RlvMinimumFocusDistance = 0.1f;
        // The head above the avatar's position, as the camera's own eye height
        private const float RlvAvatarHeadHeight = 0.7f;
        // The viewer's default image, which is not a grid asset
        private static readonly WorldEffectImage s_rlvPlainImage = new(CameraRestrictions.DefaultTexture, 1, 1, [128, 128, 128, 255]);
        private RlvVisualEffects? _rlvEffects;
        private Guid _rlvOverlayTextureId;
        private Guid _rlvWorldTextureId;

        /// <summary>The effects the world view draws, or null while RLV is off.</summary>
        public RlvVisualEffects? WorldRlvEffects => _rlv is { Enabled: true } ? _rlvEffects : null;

        /// <summary>The active overlay's picture once it is loaded.</summary>
        public WorldEffectImage? WorldRlvOverlayImage { get; private set; }

        /// <summary><c>@setcam_textures</c>: the picture every world surface shows.</summary>
        public WorldEffectImage? WorldTextureOverride { get; private set; }

        /// <summary>Other avatars farther than this are silhouettes (<c>@setcam_avdist</c>); null for no limit.</summary>
        private float? RlvSilhouetteDistance => _rlv is { Enabled: true } rlv ? rlv.Permissions.GetCameraRestrictions().AvDist : null;

        private void AttachRlvEffects(RlvClient? rlv)
        {
            if (_rlvEffects is { } old)
            {
                old.Changed -= OnRlvEffectsChanged;
            }

            _rlvEffects = rlv?.Service.Effects;
            if (_rlvEffects is { } current)
            {
                current.Changed += OnRlvEffectsChanged;
            }
        }

        private void OnRlvEffectsChanged(object? sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(RefreshRlvEffects);
        }

        private void RefreshRlvEffects()
        {
            OnPropertyChanged(nameof(WorldRlvEffects));
            var overlay = WorldRlvEffects?.Current.Overlay?.Texture ?? Guid.Empty;
            if (overlay != _rlvOverlayTextureId)
            {
                _rlvOverlayTextureId = overlay;
                WorldRlvOverlayImage = null;
                OnPropertyChanged(nameof(WorldRlvOverlayImage));
                _ = LoadRlvImageAsync(
                    overlay,
                    () => _rlvOverlayTextureId == overlay,
                    image =>
                    {
                        WorldRlvOverlayImage = image;
                        OnPropertyChanged(nameof(WorldRlvOverlayImage));
                    });
            }

            var world = Guid.Empty;
            if (_rlv is { Enabled: true } rlv && rlv.Permissions.GetCameraRestrictions().Texture is { } texture)
            {
                // Without a texture of its own the restriction means the plain grey one
                world = texture == Guid.Empty ? CameraRestrictions.DefaultTexture : texture;
            }

            if (world != _rlvWorldTextureId)
            {
                _rlvWorldTextureId = world;
                WorldTextureOverride = null;
                OnPropertyChanged(nameof(WorldTextureOverride));
                _ = LoadRlvImageAsync(
                    world,
                    () => _rlvWorldTextureId == world,
                    image =>
                    {
                        WorldTextureOverride = image;
                        OnPropertyChanged(nameof(WorldTextureOverride));
                    });
            }
        }

        private async Task LoadRlvImageAsync(Guid textureId, Func<bool> stillWanted, Action<WorldEffectImage> apply)
        {
            if (textureId == CameraRestrictions.DefaultTexture)
            {
                apply(s_rlvPlainImage);
                return;
            }

            if (textureId == Guid.Empty || _session.Client is not { } client)
            {
                return;
            }

            try
            {
                var bytes = await Textures.GetTextureBytesAsync(client, textureId, _sessionLifetime.Token).ConfigureAwait(true);
                var decoded = bytes is null
                    ? null
                    : await UiImageDecodeGate.Shared.RunAsync(() => TextureImageService.DecodeTextureToRgba(bytes, 1024)).ConfigureAwait(true);
                if (stillWanted() == false)
                {
                    return;
                }

                DiagnosticsHub.Record("rlv-image", decoded is null ? "RLV picture unavailable." : "RLV picture loaded.", new
                {
                    textureId,
                    width = decoded?.Width,
                    height = decoded?.Height,
                });
                if (decoded is not null)
                {
                    apply(new WorldEffectImage(textureId, decoded.Width, decoded.Height, decoded.Rgba));
                }
            }
            catch (OperationCanceledException)
            {
                // The session ended
            }
            catch (Exception exception)
            {
                DiagnosticsHub.Record("rlv-image", "RLV picture failed.", new { textureId, error = exception.Message });
            }
        }

        /// <summary><c>@setcam_focus</c>. False when the target is not in view of the simulator or the focus is locked.</summary>
        private bool SetRlvCameraFocus(Guid? target, Vector3? position, float? distance, Vector3? direction)
        {
            Vector3 focus;
            var range = distance ?? 0f;
            if (target is { } id)
            {
                if (RenderScene.TryGetObject(id, out var worldObject) == false || worldObject is null)
                {
                    return false;
                }

                focus = RlvWorldPosition(worldObject).Position;
                if (worldObject.Shape == WorldPrimitiveShape.Avatar)
                {
                    focus += new Vector3(0f, 0f, RlvAvatarHeadHeight);
                }

                range = distance ?? worldObject.Scale.Length();
            }
            else if (position is { } place)
            {
                focus = place;
            }
            else
            {
                return false;
            }

            var towardsEye = direction ?? RenderCamera.CapturePose().Eye - focus;
            towardsEye = towardsEye.LengthSquared() < 0.0001f ? Vector3.UnitX : Vector3.Normalize(towardsEye);
            var eye = focus + towardsEye * MathF.Max(range, RlvMinimumFocusDistance);
            if (RenderCamera.RlvLimits.FocusLocked)
            {
                return false;
            }

            RenderCamera.AnimateTo(eye, focus);
            DiagnosticsHub.Record("rlv-setcam-focus", "RLV camera focus.", new { target, eye = eye.ToString(), focus = focus.ToString() });
            return true;
        }

        /// <summary>A linked part's place is relative to its root, and a worn one's to the avatar.</summary>
        private (Vector3 Position, Quaternion Rotation) RlvWorldPosition(WorldSceneObject worldObject, int depth = 0)
        {
            if (worldObject.ParentLocalId == 0
                || worldObject.Shape == WorldPrimitiveShape.Avatar
                || depth > 3
                || RenderScene.TryGetObjectByLocalId(worldObject.ParentLocalId, out var parent) == false
                || parent is null)
            {
                return (worldObject.Position, worldObject.Rotation);
            }

            var (position, rotation) = RlvWorldPosition(parent, depth + 1);
            return (position + Vector3.Transform(worldObject.Position, rotation), Quaternion.Normalize(rotation * worldObject.Rotation));
        }

        private bool SetRlvCameraMode(RlvCameraMode mode)
        {
            switch (mode)
            {
                case RlvCameraMode.Mouselook:
                    SetMouselook(true);
                    return IsMouselook;
                case RlvCameraMode.ThirdPerson:
                    SetMouselook(false);
                    return true;
                default:
                    SetMouselook(false);
                    RenderCamera.ResetView();
                    return true;
            }
        }

        private object RlvEffectsSnapshot()
        {
            var effects = WorldRlvEffects;
            var now = effects?.Now ?? 0;
            var current = effects?.Current ?? RlvEffectSnapshot.Empty;
            return new
            {
                overlay = current.Overlay is { } overlay
                    ? new
                    {
                        overlay.Sender,
                        overlay.Texture,
                        loaded = WorldRlvOverlayImage is not null,
                        alpha = overlay.Alpha.At(now).X,
                        tint = overlay.Tint.At(now).ToString(),
                        overlay.BlocksTouch,
                    }
                    : null,
                spheres = Array.ConvertAll([.. current.Spheres], sphere => new
                {
                    sphere.Sender,
                    mode = sphere.Mode.ToString(),
                    origin = sphere.Origin.ToString(),
                    parameters = sphere.Parameters.At(now).ToString(),
                    distanceMin = sphere.DistanceMin.At(now).X,
                    distanceMax = sphere.DistanceMax.At(now).X,
                    valueMin = sphere.ValueMin.At(now).X,
                    valueMax = sphere.ValueMax.At(now).X,
                    extend = sphere.Extend.ToString(),
                    sphere.TweenSeconds,
                }),
                worldTexture = _rlvWorldTextureId,
                worldTextureLoaded = WorldTextureOverride is not null,
                silhouetteDistance = RlvSilhouetteDistance,
            };
        }
    }
}

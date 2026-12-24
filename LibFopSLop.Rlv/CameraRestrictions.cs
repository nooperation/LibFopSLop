using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;

namespace LibFopSLop.Rlv
{
    public class CameraRestrictions
    {
        /// <summary>The viewer's default diffuse texture (IMG_DEFAULT), forced by <c>@setcam_textures</c> without a UUID.</summary>
        public static readonly Guid DefaultTexture = new("d2114404-dd59-4a4d-8e6c-49359e91bbf0");

        /// <summary>The viewer's default vertical field of view, 60 degrees (DEFAULT_FIELD_OF_VIEW).</summary>
        public const float DefaultFieldOfView = MathF.PI / 3f;

        public bool IsLocked { get; }

        /// <summary><c>@setcam_mouselook</c>: mouselook is refused, and left when it arrives.</summary>
        public bool MouselookBlocked { get; }

        /// <summary>
        /// Whether mouselook is allowed (RlvActions::canChangeToMouselook): not under <c>@setcam_mouselook</c> and no
        /// minimum camera distance above zero.
        /// </summary>
        public bool CanMouselook => MouselookBlocked == false && (AvDistMin is not { } minimum || minimum == 0f);

        /// <summary>
        /// The field-of-view floor in radians from <c>@setcam_fovmin</c> and the legacy <c>@camzoommin:&lt;m&gt;</c>, which
        /// the reference turns into a floor of 60 degrees / m (RlvBehaviourCamZoomMinMaxHandler); the largest wins.
        /// </summary>
        public float? FieldOfViewMin { get; }

        /// <summary>The field-of-view ceiling from <c>@setcam_fovmax</c> and <c>@camzoommax:&lt;m&gt;</c>; the smallest wins.</summary>
        public float? FieldOfViewMax { get; }

        public float? ZoomMin { get; }
        public float? ZoomMax { get; }

        public float? DrawMin { get; }
        public float? DrawMax { get; }

        public float? DrawAlphaMin { get; }
        public float? DrawAlphaMax { get; }

        public float? FovMin { get; }
        public float? FovMax { get; }

        public float? AvDistMin { get; }
        public float? AvDistMax { get; }
        public float? AvDist { get; }

        public Vector3? DrawColor { get; }

        public Guid? Texture { get; }

        private const float MinColorValue = 0.0f;
        private const float MaxColorValue = 1.0f;

        internal CameraRestrictions(IRestrictionProvider restrictionProvider)
        {
            ZoomMin = GetRestrictionValueMax(restrictionProvider, RlvRestrictionType.CamZoomMin);
            FovMin = GetRestrictionValueMax(restrictionProvider, RlvRestrictionType.SetCamFovMin);
            AvDistMin = GetRestrictionValueMax(restrictionProvider, RlvRestrictionType.SetCamAvDistMin);
            ZoomMax = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamZoomMax);
            DrawMin = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamDrawMin);
            DrawMax = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamDrawMax);
            DrawAlphaMin = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamDrawAlphaMin);
            DrawAlphaMax = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamDrawAlphaMax);
            FovMax = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.SetCamFovMax);
            AvDistMax = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.SetCamAvDistMax);
            AvDist = GetRestrictionValueMin(restrictionProvider, RlvRestrictionType.CamAvDist);

            if (TryGetCamDrawColor(restrictionProvider, out var camDrawColor))
            {
                DrawColor = camDrawColor;
            }
            if (TryGetCamTexture(restrictionProvider, out var camtextures))
            {
                Texture = camtextures;
            }

            IsLocked = restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetCamUnlock).Count != 0;
            MouselookBlocked = restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetCamMouselook).Count != 0;
            FieldOfViewMin = CombineFieldOfView(restrictionProvider, RlvRestrictionType.SetCamFovMin, RlvRestrictionType.CamZoomMin, true);
            FieldOfViewMax = CombineFieldOfView(restrictionProvider, RlvRestrictionType.SetCamFovMax, RlvRestrictionType.CamZoomMax, false);
        }

        private static float? GetRestrictionValueMax(IRestrictionProvider restrictionProvider, RlvRestrictionType restrictionType)
        {
            if (RlvPermissionsService.TryGetRestrictionValueMax(restrictionProvider, restrictionType, out var value))
            {
                return value;
            }

            return null;
        }

        private static float? GetRestrictionValueMin(IRestrictionProvider restrictionProvider, RlvRestrictionType restrictionType)
        {
            if (RlvPermissionsService.TryGetRestrictionValueMin(restrictionProvider, restrictionType, out var value))
            {
                return value;
            }

            return null;
        }

        private static float? CombineFieldOfView(IRestrictionProvider restrictionProvider, RlvRestrictionType fovType, RlvRestrictionType zoomType, bool largest)
        {
            float? result = null;
            foreach (var restriction in restrictionProvider.GetRestrictionsByType(fovType))
            {
                if (restriction.Args.Count > 0 && restriction.Args[0] is float angle)
                {
                    result = Pick(result, angle, largest);
                }
            }

            foreach (var restriction in restrictionProvider.GetRestrictionsByType(zoomType))
            {
                // No option means a multiplier of 1; a multiplier of zero has no field of view to give.
                var multiplier = restriction.Args.Count > 0 && restriction.Args[0] is float value ? value : 1f;
                if (multiplier > 0f && float.IsFinite(multiplier))
                {
                    result = Pick(result, DefaultFieldOfView / multiplier, largest);
                }
            }

            return result;
        }

        private static float Pick(float? current, float value, bool largest)
        {
            if (current is not { } existing)
            {
                return value;
            }

            return largest ? Math.Max(existing, value) : Math.Min(existing, value);
        }

        private static float ClampColorValue(float value)
        {
            return Math.Min(MaxColorValue, Math.Max(MinColorValue, value));
        }

        private static bool TryGetCamDrawColor(IRestrictionProvider restrictionProvider, out Vector3? camDrawColor)
        {
            camDrawColor = default;

            var restrictions = restrictionProvider
                .GetRestrictionsByType(RlvRestrictionType.CamDrawColor)
                .Where(n => n.Args.Count == 3 && n.Args.All(arg => arg is float))
                .ToList();
            if (restrictions.Count == 0)
            {
                camDrawColor = default;
                return false;
            }

            var camDrawColorResult = new Vector3();
            foreach (var restriction in restrictions)
            {
                camDrawColorResult.X += ClampColorValue((float)restriction.Args[0]);
                camDrawColorResult.Y += ClampColorValue((float)restriction.Args[1]);
                camDrawColorResult.Z += ClampColorValue((float)restriction.Args[2]);
            }

            camDrawColorResult.X /= restrictions.Count;
            camDrawColorResult.Y /= restrictions.Count;
            camDrawColorResult.Z /= restrictions.Count;

            camDrawColor = camDrawColorResult;
            return true;
        }

        private static bool TryGetCamTexture(IRestrictionProvider restrictionProvider, [NotNullWhen(true)] out Guid? textureUUID)
        {
            var restrictions = restrictionProvider.GetRestrictionsByType(RlvRestrictionType.SetCamTextures);
            if (restrictions.Count == 0)
            {
                textureUUID = null;
                return false;
            }

            var lastRestriction = restrictions[restrictions.Count - 1];
            if (lastRestriction.Args.Count == 0)
            {
                textureUUID = Guid.Empty;
                return true;
            }

            if (lastRestriction.Args[0] is Guid restrictionTexture)
            {
                textureUUID = restrictionTexture;
                return true;
            }

            textureUUID = null;
            return false;
        }
    }
}

using System.Numerics;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        private const float EditZoom = 0.666f;
        private const float EditRaise = MathF.PI / 6f;
        private const float HighestEditPitch = MathF.PI * 85f / 180f;
        private const float NearestEditDistance = 0.5f;

        /// <summary>
        /// "Move the camera to what I edit" (EditCameraMovement): from the usual view behind the avatar, the camera looks at the
        /// object, comes a third nearer and rises 30 degrees (update_camera, llviewermenu.cpp:3299). False when the user has
        /// already placed the camera, or for a HUD.
        /// </summary>
        public bool LookAtEditedObject(Guid objectId)
        {
            EnsureUiThread();
            if (Camera is not { IsFollowingAvatar: true, Flycam: false, Mouselook: false } camera || Scene is not { } scene || scene.IsHudObject(objectId)
                || scene.TryGetRenderTransform(objectId, out var transform) == false)
            {
                return false;
            }

            var focus = transform.Translation;
            camera.AnimateTo(EditCameraEye(camera.CapturePose().Eye, focus), focus);
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>cameraZoomIn(0.666) and cameraOrbitOver(30 degrees) on the line from the object to the camera.</summary>
        public static Vector3 EditCameraEye(Vector3 eye, Vector3 focus)
        {
            var offset = eye - focus;
            var flat = new Vector2(offset.X, offset.Y);
            var distance = MathF.Max(offset.Length() * EditZoom, NearestEditDistance);
            var direction = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : new Vector2(-1f, 0f);
            var pitch = MathF.Min(MathF.Atan2(offset.Z, flat.Length()) + EditRaise, HighestEditPitch);
            return focus + new Vector3(direction * (MathF.Cos(pitch) * distance), MathF.Sin(pitch) * distance);
        }

        /// <summary>Back behind the avatar when the edit window closes (LLFloaterTools::onClose, llfloatertools.cpp:908).</summary>
        public void EndEditCamera()
        {
            EnsureUiThread();
            if (Camera is { Flycam: false, Mouselook: false } camera)
            {
                camera.ResetView();
                RequestNextFrameRendering();
            }
        }
    }
}

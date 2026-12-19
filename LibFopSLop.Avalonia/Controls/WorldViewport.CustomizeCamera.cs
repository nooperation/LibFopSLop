using System.Numerics;
using LibFopSLop.Avalonia.Character;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>The eye and focus of the last customize camera move (diagnostics), region coordinates.</summary>
        public (Vector3 Eye, Vector3 Focus)? LastCustomizeCamera { get; private set; }

        /// <summary>
        /// Moves the camera to a subpart of the self avatar (LLMorphView::updateCamera, llmorphview.cpp:128-153): the focus is
        /// the joint plus the target offset and the eye the joint plus the camera offset, both turned by the avatar's root
        /// rotation, gliding there over the zoom transition. One-shot, like the official; returns false before the self
        /// avatar has a skinned pose.
        /// </summary>
        public bool FocusCustomizeCamera(SecondLifeSubpartCamera subpart)
        {
            ArgumentNullException.ThrowIfNull(subpart);
            EnsureUiThread();
            if (Scene is not { } scene || Camera is not { } camera)
            {
                return false;
            }

            var selfId = scene.CaptureSelfAvatarPresentation().AvatarId;
            var joint = SecondLifeAvatarGeometryBuilder.Skeleton.IndexOf(subpart.Joint);
            if (selfId == Guid.Empty || joint < 0)
            {
                return false;
            }

            Vector3 jointLocal;
            lock (scene.AvatarSkinFrameLock)
            {
                if (scene.CaptureAvatarSkinFrame().Poses.TryGetValue(selfId, out var pose) == false || pose.WorldMatrices.Length <= joint)
                {
                    return false;
                }

                jointLocal = pose.WorldMatrices[joint].Translation;
            }

            if (_selfSkin.State.TryGetRootMatrix(selfId, out var root) == false)
            {
                return false;
            }

            var rotation = Matrix4x4.Decompose(root, out _, out var rootRotation, out _)
                ? Quaternion.Normalize(rootRotation)
                : Quaternion.Identity;
            var jointWorld = Vector3.Transform(jointLocal, root);
            var focus = jointWorld + Vector3.Transform(subpart.TargetOffset, rotation);
            var eye = jointWorld + Vector3.Transform(subpart.CameraOffset, rotation);
            camera.CustomizeZoomLimits = true;
            camera.AnimateTo(eye, focus);
            LastCustomizeCamera = (eye, focus);
            RequestNextFrameRendering();
            return true;
        }

        /// <summary>changeCameraToDefault after customizing: the camera follows the avatar again.</summary>
        public void EndCustomizeCamera()
        {
            EnsureUiThread();
            LastCustomizeCamera = null;
            if (Camera is { } camera)
            {
                camera.CustomizeZoomLimits = false;
                camera.ResetView();
            }
            RequestNextFrameRendering();
        }
    }
}

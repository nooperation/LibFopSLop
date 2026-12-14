using System.Diagnostics;
using System.Numerics;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>Diagnostics: moving roots dead-reckoned on the last frame.</summary>
        internal int MovingInterpolatedObjects => _movingInterpolatedObjects;

        /// <summary>
        /// Diagnostics: gives an observed object simulator-style motion so the viewer-side
        /// interpolation path (LLViewerObject::idleUpdate) can be exercised offline. Values are in
        /// Second Life region axes; omitted components keep the object's current motion.
        /// </summary>
        public bool SetObjectMotion(
            Guid objectId,
            Vector3? velocity = null,
            Vector3? acceleration = null,
            Vector3? angularVelocity = null,
            bool? isMoving = null)
        {
            EnsureUiThread();
            if (objectId == Guid.Empty
                || Scene is not { } scene
                || scene.TryGetObject(objectId, out var worldObject) == false
                || worldObject is null)
            {
                return false;
            }

            scene.AddOrUpdate(worldObject with
            {
                Velocity = velocity ?? worldObject.Velocity,
                Acceleration = acceleration ?? worldObject.Acceleration,
                AngularVelocity = angularVelocity ?? worldObject.AngularVelocity,
                IsMoving = isMoving ?? true,
                MotionTimestamp = Stopwatch.GetTimestamp(),
            });
            RequestNextFrameRendering();
            return true;
        }
    }
}

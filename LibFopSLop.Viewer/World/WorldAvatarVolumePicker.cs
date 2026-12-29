using System.Numerics;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Avatar picking the way LLVOAvatar::lineSegmentIntersect does it: the ray is tested against the avatar's
    /// collision volumes (avatar_skeleton.xml collision_volume joints, each a unit sphere under the volume's world
    /// matrix including its scale), not against the skinned body. Rigged attachments are not picked
    /// (LLToolPie passes pick_rigged = false), so the body and every rigged mesh resolve to the avatar through
    /// these volumes. Non-rigged attachments are still picked by their geometry, and LLPipeline's
    /// ATTACHMENT_OVERRIDE_DIST rule decides between the two (<see cref="AvatarOverridesAttachment"/>).
    /// </summary>
    public static class WorldAvatarVolumePicker
    {
        /// <summary>
        /// LLPipeline::lineSegmentIntersectInWorld: an attachment hit is kept over an avatar hit when it lies within
        /// this distance behind the avatar's collision volume hit.
        /// </summary>
        public const float AttachmentOverrideDistance = 0.1f;

        /// <summary>
        /// Intersects a render-space ray with one avatar's collision volumes.
        /// </summary>
        /// <param name="poseWorldMatrices">The avatar's skeleton pose (avatar space, bone scale included).</param>
        /// <param name="volumeStart">First collision volume index (<c>SecondLifeSkeleton.CollisionVolumeStart</c>).</param>
        /// <param name="root">The avatar root as presented in the skin palette (Second Life region space).</param>
        /// <param name="ray">Render-space ray with a unit direction.</param>
        /// <param name="maxDistance">Only hits nearer than this count (the end of the official pick segment).</param>
        /// <param name="distance">Distance along the ray of the nearest volume hit.</param>
        public static bool TryIntersect(
            ReadOnlySpan<Matrix4x4> poseWorldMatrices,
            int volumeStart,
            in Matrix4x4 root,
            in WorldRay ray,
            float maxDistance,
            out float distance)
        {
            distance = float.PositiveInfinity;
            var origin = SecondLifeCoordinates.ToSecondLifePosition(ray.Origin);
            var direction = SecondLifeCoordinates.ToSecondLifePosition(ray.Direction);
            var found = false;
            for (var index = Math.Max(0, volumeStart); index < poseWorldMatrices.Length; index++)
            {
                var world = poseWorldMatrices[index] * root;
                if (Matrix4x4.Invert(world, out var inverse) == false)
                {
                    continue;
                }

                // An affine map keeps the ray parameter, so t found against the unit sphere in volume space is the
                // world distance along the unit world direction.
                var localOrigin = Vector3.Transform(origin, inverse);
                var localDirection = Vector3.TransformNormal(direction, inverse);
                if (TryIntersectUnitSphere(localOrigin, localDirection, out var t)
                    && t < distance
                    && t <= maxDistance)
                {
                    distance = t;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// ray_sphere (llmath/raytrace.cpp) for the unit sphere at the origin: the entry point when the ray enters
        /// the sphere, the exit point when it starts inside, nothing when the sphere is behind the ray.
        /// </summary>
        internal static bool TryIntersectUnitSphere(Vector3 origin, Vector3 direction, out float t)
        {
            t = 0f;
            var a = Vector3.Dot(direction, direction);
            if (a <= 0f || float.IsFinite(a) == false)
            {
                return false;
            }

            var b = Vector3.Dot(origin, direction);
            var c = Vector3.Dot(origin, origin) - 1f;
            var discriminant = b * b - a * c;
            if (discriminant < 0f)
            {
                return false;
            }

            var root = MathF.Sqrt(discriminant);
            var exit = (-b + root) / a;
            if (exit < 0f)
            {
                return false;
            }

            var entry = (-b - root) / a;
            t = entry > 0f ? entry : exit;
            return true;
        }

        /// <summary>
        /// The LLPipeline::lineSegmentIntersectInWorld merge: an avatar hit replaces the nearest world hit unless that
        /// hit is an attachment lying no more than <see cref="AttachmentOverrideDistance"/> beyond the avatar hit.
        /// </summary>
        public static bool AvatarOverridesAttachment(bool previousHitIsAttachment, float previousDistance, float avatarDistance)
        {
            return previousHitIsAttachment == false
                || float.IsFinite(previousDistance) == false
                || previousDistance - avatarDistance > AttachmentOverrideDistance;
        }
    }
}

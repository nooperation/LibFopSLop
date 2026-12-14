using System.Numerics;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Controls
{
    public sealed partial class WorldViewport
    {
        /// <summary>
        /// A selection/grab point-at change: the target object and the hit point in its local frame.
        /// <see cref="Guid.Empty"/> clears the hint (the official LLHUDEffectPointAt clear row).
        /// </summary>
        public sealed record WorldPointAtRequest(Guid ObjectId, Vector3 LocalOffset, bool Grab);

        /// <summary>
        /// Raised when the selection or grab hint should be broadcast. The official viewer sends
        /// LL_HUD_EFFECT_POINTAT from LLSelectMgr::updatePointAt and LLToolGrabBase::handleObjectHit;
        /// avatars, attachments and HUDs are skipped because LLAgentCamera::setPointAt refuses them.
        /// </summary>
        public event EventHandler<WorldPointAtRequest>? PointAtChanged;

        /// <summary>
        /// A selection look-at change: the newly selected object (or empty when the selection cleared)
        /// and the local hit offset. LLAgentCamera::setLookAt is driven by the selection
        /// (LOOKAT_TARGET_SELECT) independently of the point-at hint, and avatars are valid targets.
        /// </summary>
        public sealed record WorldLookAtRequest(Guid ObjectId, Vector3 LocalOffset);

        /// <summary>Raised whenever <see cref="SetSelectedObject"/> changes the selection.</summary>
        public event EventHandler<WorldLookAtRequest>? LookAtChanged;

        internal void PublishPointAt(WorldSceneObject? worldObject, Vector3? localOffset = null, bool grab = false)
        {
            Func<uint, WorldSceneObject?>? parentResolver = Scene is { } scene
                ? localId => scene.TryGetObjectByLocalId(localId, out var parent) ? parent : null
                : null;
            var request = CreatePointAtRequest(worldObject, localOffset ?? Vector3.Zero, grab, parentResolver);
            PointAtChanged?.Invoke(this, request ?? new WorldPointAtRequest(Guid.Empty, Vector3.Zero, false));
        }

        /// <summary>
        /// Builds the hint request for a target, or null when the target cannot be pointed at (cleared
        /// instead). Mirrors LLAgentCamera::setPointAt, which refuses avatars and attachments; the
        /// resolver walks the linkset parents so a part of an avatar's worn object is refused too.
        /// </summary>
        internal static WorldPointAtRequest? CreatePointAtRequest(
            WorldSceneObject? worldObject,
            Vector3 localOffset,
            bool grab,
            Func<uint, WorldSceneObject?>? parentResolver = null)
        {
            if (worldObject is null
                || worldObject.Shape == WorldPrimitiveShape.Avatar
                || worldObject.AttachmentPoint != 0)
            {
                return null;
            }

            if (parentResolver is not null)
            {
                var current = worldObject;
                for (var depth = 0; depth < 64; depth++)
                {
                    if (current.ParentLocalId == 0)
                    {
                        break;
                    }

                    var parent = parentResolver(current.ParentLocalId);
                    if (parent is null)
                    {
                        break;
                    }

                    if (parent.Shape == WorldPrimitiveShape.Avatar)
                    {
                        return null;
                    }

                    current = parent;
                }
            }

            return new WorldPointAtRequest(worldObject.Id, localOffset, grab);
        }

        /// <summary>Converts a scene-frame hit into the object-local offset POINTAT packs.</summary>
        internal static Vector3 PointAtLocalOffset(WorldSceneObject worldObject, Vector3 sceneHit)
        {
            var delta = sceneHit - worldObject.Position;
            var rotation = worldObject.Rotation;
            if (rotation.LengthSquared() < 0.000001f)
            {
                return delta;
            }

            return Vector3.Transform(delta, Quaternion.Conjugate(Quaternion.Normalize(rotation)));
        }
    }
}

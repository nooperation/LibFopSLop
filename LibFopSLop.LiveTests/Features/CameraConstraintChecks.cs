using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class CameraConstraintChecks
    {
        /// <summary>
        /// Builds a wall behind the avatar, aims a third-person camera further behind it, and waits for the
        /// simulator's CameraConstraint plane. The AgentUpdate CameraCenter is avatar-relative here via
        /// Camera.CenterOffset, exactly as the viewer reports its real camera.
        /// </summary>
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            _ = observer;
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarLocationMissing");
            var position = location.Position;

            // A wall south of the avatar, thin along Y; the camera sits further south, so the simulator's
            // camera-collision ray from the avatar to CameraCenter crosses the slab regardless of facing.
            var wallPosition = position + new Vector3(0, -2.5f, 0.5f);
            var wall = new ObjectTransform(
                Position: wallPosition,
                Scale: new Vector3(4f, 0.25f, 3f));
            await owner.Objects.SetTransformAsync(objectId, wall, token);
            var observed = owner.Objects.GetObserved().FirstOrDefault(item => item.Id == objectId);
            if (observed is null)
            {
                throw new LiveCheckException("CameraWallNotObserved");
            }

            // The camera sits beyond the wall relative to the avatar, so the view line crosses the prim.
            var offset = new Vector3(0, -4f, 1.5f);
            owner.Camera.CenterOffset = offset;
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                using var constraints = owner.Subscribe<CameraConstraintEvent>();
                Vector4? plane = null;
                try
                {
                    await foreach (var constraint in constraints.ReadAllAsync(stop.Token))
                    {
                        plane = constraint.Plane;
                        break;
                    }
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "camera-constraint",
                    code = plane is null ? "CameraConstraintNotObserved" : "CameraConstraintObserved",
                    objectId,
                    avatarPosition = new { x = position.X, y = position.Y, z = position.Z },
                    wallPosition = new { x = wallPosition.X, y = wallPosition.Y, z = wallPosition.Z },
                    cameraOffset = new { x = offset.X, y = offset.Y, z = offset.Z },
                    plane = plane is { } value ? new { x = value.X, y = value.Y, z = value.Z, w = value.W } : null,
                    cachedPlane = owner.Camera.ConstraintPlane is { } cached
                        ? new { x = cached.X, y = cached.Y, z = cached.Z, w = cached.W }
                        : null,
                }));

                if (plane is null)
                {
                    throw new LiveCheckException("CameraConstraintNotObserved");
                }
            }
            finally
            {
                owner.Camera.CenterOffset = Vector3.Zero;
            }
        }
    }
}

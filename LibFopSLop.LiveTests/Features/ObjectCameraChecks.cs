using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectCameraChecks
    {
        // The script needs PERMISSION_CONTROL_CAMERA before llSetCameraParams has any effect; the touch toggles it.
        private const string CameraSource = """
            integer armed;

            default
            {
                state_entry()
                {
                    // Ask at start instead of on touch so the request does not depend on touch delivery to the script.
                    llRequestPermissions(llGetOwner(), PERMISSION_CONTROL_CAMERA | PERMISSION_TRACK_CAMERA);
                }

                touch_start(integer count)
                {
                    if (armed != 0)
                    {
                        llClearCameraParams();
                        armed = 0;
                    }
                    else
                    {
                        llRequestPermissions(llDetectedKey(0), PERMISSION_CONTROL_CAMERA | PERMISSION_TRACK_CAMERA);
                    }
                }

                run_time_permissions(integer permissions)
                {
                    if ((permissions & PERMISSION_CONTROL_CAMERA) != 0)
                    {
                        llSetCameraParams([CAMERA_ACTIVE, 1, CAMERA_DISTANCE, 3.0, CAMERA_BEHINDNESS_ANGLE, 0.0]);
                        armed = 1;
                    }
                }
            }
            """;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10)
                ?? throw new LiveCheckException("ScriptsFolderMissing");
            var nonce = Guid.NewGuid().ToString("N");
            var personal = await owner.Inventory.CreateScriptAsync(folder.Id, "LibFopSLop camera " + nonce, "Camera source probe", token);
            try
            {
                var compiled = await owner.Inventory.UploadScriptAsync(personal.Id, CameraSource, token);
                if (compiled.Compiled != true)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-camera",
                        code = "CameraSourceCompileFailed",
                        errors = compiled.Errors,
                    }));
                    throw new LiveCheckException("CameraSourceCompileUnconfirmed");
                }

                using var questions = owner.Subscribe<ScriptPermissionRequestEvent>();
                using var properties = owner.Subscribe<CameraFollowPropertiesEvent>();
                using var cleared = owner.Subscribe<CameraFollowClearedEvent>();

                var inserted = await owner.Objects.InsertScriptAsync(objectId, personal.Id, running: true, token);
                if (inserted.State.Running != true)
                {
                    throw new LiveCheckException("CameraSourceNotRunning");
                }

                var request = await ReadAsync(questions, item => item.Request.ObjectId == objectId, TimeSpan.FromSeconds(30), token)
                    ?? throw new LiveCheckException("CameraPermissionNotRequested");
                if ((request.Request.Requested & ScriptPermissions.ControlCamera) == 0)
                {
                    throw new LiveCheckException("CameraPermissionRequestedWrongBits");
                }

                await owner.Scripts.AnswerPermissionsAsync(request.Request.Id, ScriptPermissions.ControlCamera, token);
                var follow = await ReadAsync(properties, item => item.SourceId == objectId, TimeSpan.FromSeconds(30), token)
                    ?? throw new LiveCheckException("CameraFollowPropertiesNotObserved");
                var distance = follow.Properties.FirstOrDefault(row => row.Type == CameraPropertyType.Distance);
                if (Math.Abs(distance.Value - 3.0f) > 0.01f)
                {
                    throw new LiveCheckException("CameraFollowDistanceDidNotMatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraFollowObserved",
                    objectId,
                    properties = follow.Properties.Select(row => new { row.Type, row.Value }).ToArray(),
                }));

                await owner.Objects.RequestTouchAsync(objectId, token);
                var clearedEvent = await ReadAsync(cleared, item => item.SourceId == objectId, TimeSpan.FromSeconds(30), token)
                    ?? throw new LiveCheckException("CameraFollowClearNotObserved");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraFollowCleared",
                    objectId = clearedEvent.SourceId,
                }));
                await observer.Objects.RequestTouchAsync(objectId, token);
            }
            finally
            {
                await ScopedCleanupAsync(owner, personal.Id, token);
            }
        }

        private static async Task<T?> ReadAsync<T>(EventSubscription<T> subscription, Predicate<T> match, TimeSpan wait, CancellationToken token)
            where T : ClientEvent
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(wait);
            try
            {
                await foreach (var update in subscription.ReadAllAsync(deadline.Token))
                {
                    if (match(update) == true)
                    {
                        return update;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
            }

            return default;
        }

        private static async Task ScopedCleanupAsync(SecondLifeClient owner, Guid scriptItemId, CancellationToken token)
        {
            // The lifecycle harness removes the object and its task inventory; the personal copy is trashed and purged here.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30), TimeProvider.System);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cleanup.Token);
            try
            {
                await owner.Inventory.TrashItemAsync(scriptItemId, linked.Token);
                await owner.Inventory.DeleteTrashedItemAsync(scriptItemId, linked.Token);
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }
    }
}

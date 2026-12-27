using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ObjectCameraChecks
    {
        // Camera control is an automatic permission for attachments and seated objects; a world-root cube
        // cannot be granted it. The nonce proves the script ran and reports the actual permission mask.
        private static string BuildSource(string nonce)
        {
            return $$"""
                integer armed;

                default
                {
                    state_entry()
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}} started");
                    }

                    attach(key id)
                    {
                        if (id != NULL_KEY)
                        {
                            llRequestPermissions(llGetOwner(), PERMISSION_CONTROL_CAMERA | PERMISSION_TRACK_CAMERA);
                        }
                    }

                    run_time_permissions(integer permissions)
                    {
                        if ((permissions & PERMISSION_CONTROL_CAMERA) != 0)
                        {
                            llInstantMessage(llGetOwner(), "{{nonce}} granted " + (string)permissions);
                            llSetCameraParams([CAMERA_ACTIVE, 1, CAMERA_DISTANCE, 3.0, CAMERA_BEHINDNESS_ANGLE, 0.0]);
                            armed = 1;
                            llSetTimerEvent(2.0);
                        }
                        else
                        {
                            llInstantMessage(llGetOwner(), "{{nonce}} denied " + (string)permissions);
                        }
                    }

                    timer()
                    {
                        llSetTimerEvent(0.0);
                        if (armed != 0)
                        {
                            llClearCameraParams();
                            armed = 0;
                            llInstantMessage(llGetOwner(), "{{nonce}} cleared");
                        }
                    }
                }
                """;
        }

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10)
                ?? throw new LiveCheckException("ScriptsFolderMissing");
            var nonce = Guid.NewGuid().ToString("N");
            var source = BuildSource(nonce);
            var personal = await owner.Inventory.CreateScriptAsync(folder.Id, "LibFopSLop camera " + nonce, "Camera source probe", token);
            var attached = false;
            try
            {
                var compiled = await owner.Inventory.UploadScriptAsync(personal.Id, source, token);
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

                using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
                using var questions = owner.Subscribe<ScriptPermissionRequestEvent>();
                using var properties = owner.Subscribe<CameraFollowPropertiesEvent>();
                using var cleared = owner.Subscribe<CameraFollowClearedEvent>();

                var inserted = await owner.Objects.InsertScriptAsync(objectId, personal.Id, running: true, token);
                if (inserted.State?.Running != true)
                {
                    throw new LiveCheckException("CameraSourceNotRunning");
                }

                var started = await ReadAsync(messages,
                    item => item.ObjectId == objectId && item.Text == nonce + " started", TimeSpan.FromSeconds(20), token)
                    ?? throw new LiveCheckException("CameraScriptNotExecuted");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraScriptExecuted",
                    objectId,
                    started.ObjectId,
                }));

                var attachedState = await owner.Objects.AttachAsync(objectId, AttachmentPoint.Chest, cancellationToken: token);
                if (attachedState.ParentLocalId == 0)
                {
                    throw new LiveCheckException("CameraAttachmentNotObserved");
                }

                attached = true;
                var peerState = await observer.Objects.GetStateAsync(objectId, token);
                if (peerState.ParentLocalId == 0)
                {
                    throw new LiveCheckException("CameraAttachmentNotObservedByPeer");
                }

                var granted = await WaitForGrantAsync(owner, messages, questions, objectId, nonce, token);
                if (granted.Text.StartsWith(nonce + " granted", StringComparison.Ordinal) == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-camera",
                        code = "CameraPermissionDenied",
                        objectId,
                        result = granted.Text,
                    }));
                    throw new LiveCheckException("CameraPermissionDenied");
                }

                var follow = await ReadAsync(properties, item => item.SourceId == objectId, TimeSpan.FromSeconds(30), token)
                    ?? throw new LiveCheckException("CameraFollowPropertiesNotObserved");
                var distance = follow.Properties.FirstOrDefault(row => row.Type == CameraPropertyType.Distance);
                if (distance is null || Math.Abs(distance.Value - 3.0f) > 0.01f)
                {
                    throw new LiveCheckException("CameraFollowDistanceDidNotMatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraFollowObserved",
                    objectId,
                    permissionResult = granted.Text,
                    properties = follow.Properties.Select(row => new { row.Type, row.Value }).ToArray(),
                }));

                var clearedEvent = await ReadAsync(cleared, item => item.SourceId == objectId, TimeSpan.FromSeconds(30), token)
                    ?? throw new LiveCheckException("CameraFollowClearNotObserved");
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraFollowCleared",
                    objectId = clearedEvent.SourceId,
                }));
            }
            finally
            {
                await DropIfAttachedAsync(owner, objectId, attached);
                await ScopedCleanupAsync(owner, personal.Id);
            }
        }

        /// <summary>
        /// A normal attachment receives camera permission without a prompt; if a prompt is sent, answer it.
        /// </summary>
        private static async Task<ObjectInstantMessageEvent> WaitForGrantAsync(
            SecondLifeClient owner,
            EventSubscription<ObjectInstantMessageEvent> messages,
            EventSubscription<ScriptPermissionRequestEvent> questions,
            Guid objectId,
            string nonce,
            CancellationToken token)
        {
            var grant = ReadAsync(messages,
                item => item.ObjectId == objectId
                    && (item.Text.StartsWith(nonce + " granted", StringComparison.Ordinal)
                        || item.Text.StartsWith(nonce + " denied", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(30), token);
            var question = ReadAsync(questions, item => item.Request.ObjectId == objectId, TimeSpan.FromSeconds(5), token);
            var first = await Task.WhenAny(grant, question);
            if (ReferenceEquals(first, question))
            {
                var request = await question;
                if (request is not null)
                {
                    if ((request.Request.Requested & ScriptPermissions.ControlCamera) == 0)
                    {
                        throw new LiveCheckException("CameraPermissionRequestedWrongBits");
                    }

                    var answer = request.Request.Requested
                        & (ScriptPermissions.ControlCamera | ScriptPermissions.TrackCamera);
                    await owner.Scripts.AnswerPermissionsAsync(request.Request.Id, answer, token);
                }
            }

            return await grant ?? throw new LiveCheckException("CameraPermissionNotGranted");
        }

        private static async Task DropIfAttachedAsync(SecondLifeClient owner, Guid objectId, bool attached)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30), TimeProvider.System);
            try
            {
                if (attached == false)
                {
                    try
                    {
                        var state = await owner.Objects.GetStateAsync(objectId, cleanup.Token);
                        attached = state.ParentLocalId != 0;
                    }
                    catch (ObjectException)
                    {
                        // An ambiguous attach may have succeeded; make one bounded drop attempt anyway.
                        attached = true;
                    }
                }

                if (attached == true)
                {
                    await owner.Objects.DropAttachmentAsync(objectId, cleanup.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "object-camera",
                        code = "CameraAttachmentDropped",
                        objectId,
                    }));
                }
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "object-camera",
                    code = "CameraAttachmentDropUnconfirmed",
                    objectId,
                    error = error.Message,
                }));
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

        private static async Task ScopedCleanupAsync(SecondLifeClient owner, Guid scriptItemId)
        {
            // The lifecycle harness removes the object and its task inventory; the personal copy is trashed and purged here.
            // Cleanup is deliberately independent of the caller's cancellation so a failed or canceled run still tidies up.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30), TimeProvider.System);
            try
            {
                await owner.Inventory.TrashItemAsync(scriptItemId, cleanup.Token);
                await owner.Inventory.DeleteTrashedItemAsync(scriptItemId, cleanup.Token);
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
            {
            }
        }
    }
}

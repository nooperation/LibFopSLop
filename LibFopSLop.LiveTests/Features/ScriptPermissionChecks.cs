using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ScriptPermissionChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient recipient, Guid objectId, CancellationToken token, bool verifyRevocation = false)
        {
            using var questions = recipient.Subscribe<ScriptPermissionRequestEvent>();
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var nonce = $"LibFopSLop consent {Guid.NewGuid():N}";
            var timerPeriod = verifyRevocation == true ? "0.5" : "0.0";
            var source = $$"""
                integer grantedSeen = FALSE;
                default
                {
                    state_entry()
                    {
                        llRequestPermissions("{{recipient.Avatar.Id:D}}", PERMISSION_TRIGGER_ANIMATION);
                    }
                    run_time_permissions(integer permissions)
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}} " + (string)permissions + " " + (string)llGetPermissions() + " " + (string)llGetPermissionsKey());
                        if (permissions & PERMISSION_TRIGGER_ANIMATION)
                        {
                            grantedSeen = TRUE;
                            llSetTimerEvent({{timerPeriod}});
                        }
                    }
                    timer()
                    {
                        if (grantedSeen && llGetPermissions() == 0)
                        {
                            llInstantMessage(llGetOwner(), "{{nonce}} revoked " + (string)llGetPermissions());
                            llSetTimerEvent(0.0);
                        }
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, itemId, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("ScriptConsentCompilationUnconfirmed");
            }

            for (var phase = 0; phase < 2; phase++)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    if (phase == 1)
                    {
                        await owner.Objects.RequestScriptResetAsync(objectId, itemId, stop.Token);
                    }
                    var request = await ReadRequestAsync(questions, objectId, itemId, stop.Token);
                    if (request.Requested != ScriptPermissions.TriggerAnimation || request.ExperienceId != Guid.Empty)
                    {
                        throw new LiveCheckException("ScriptConsentOfferedMaskMismatch");
                    }

                    var allowed = phase == 0 ? ScriptPermissions.None : ScriptPermissions.TriggerAnimation;
                    await recipient.Scripts.AnswerPermissionsAsync(request.Id, allowed, stop.Token);
                    var expectedPrefix = $"{nonce} {(uint)allowed} {(uint)allowed} ";
                    var confirmed = false;
                    await foreach (var message in messages.ReadAllAsync(stop.Token))
                    {
                        if (message.ObjectId != objectId || message.OwnerId != owner.Avatar.Id || message.Text.StartsWith(expectedPrefix, StringComparison.Ordinal) == false)
                        {
                            continue;
                        }
                        if (phase == 1 && message.Text != expectedPrefix + recipient.Avatar.Id.ToString("D"))
                        {
                            throw new LiveCheckException("ScriptConsentRecipientReadbackMismatch");
                        }
                        confirmed = true;
                        break;
                    }
                    if (confirmed == false)
                    {
                        throw new LiveCheckException("ScriptConsentObserverEnded");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "script-permissions",
                        code = phase == 0 ? "ScriptConfirmedExplicitDenial" : "ScriptConfirmedAnimationGrantAndRecipient",
                        objectId,
                        itemId,
                    }));
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new LiveCheckException("ScriptConsentWorkflowTimeout");
                }
            }
            if (verifyRevocation == true)
            {
                await VerifyRevocationAsync(owner, recipient, messages, objectId, itemId, nonce, token);
            }
        }

        private static async Task VerifyRevocationAsync(
            SecondLifeClient owner,
            SecondLifeClient recipient,
            EventSubscription<ObjectInstantMessageEvent> messages,
            Guid objectId,
            Guid itemId,
            string nonce,
            CancellationToken token)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            try
            {
                await recipient.Scripts.RequestPermissionRevocationAsync(objectId, ScriptPermissions.TriggerAnimation, stop.Token);
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId == objectId && message.OwnerId == owner.Avatar.Id && message.Text == $"{nonce} revoked 0")
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "script-permissions",
                            code = "ScriptConfirmedAnimationPermissionRevoked",
                            objectId,
                            itemId,
                        }));
                        return;
                    }
                }
                throw new LiveCheckException("ScriptRevocationObserverEnded");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ScriptRevocationReadbackTimeout");
            }
        }

        private static async Task<ScriptPermissionRequest> ReadRequestAsync(EventSubscription<ScriptPermissionRequestEvent> questions, Guid objectId, Guid itemId, CancellationToken token)
        {
            await foreach (var prompt in questions.ReadAllAsync(token))
            {
                if (prompt.Request.ObjectId == objectId && prompt.Request.ItemId == itemId)
                {
                    return prompt.Request;
                }
            }
            throw new LiveCheckException("ScriptConsentRequestStreamEnded");
        }
    }
}

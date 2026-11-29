using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ScriptControlChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient recipient, Guid objectId, CancellationToken token)
        {
            using var questions = recipient.Subscribe<ScriptPermissionRequestEvent>();
            using var changes = recipient.Subscribe<ScriptControlsChangedEvent>();
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var itemId = script.Details.Item.Id;
            var nonce = $"LibFopSLop controls {Guid.NewGuid():N}";
            var source = $$"""
                default
                {
                    state_entry()
                    {
                        llRequestPermissions("{{recipient.Avatar.Id:D}}", PERMISSION_TAKE_CONTROLS);
                    }
                    run_time_permissions(integer permissions)
                    {
                        if (permissions & PERMISSION_TAKE_CONTROLS)
                        {
                            llTakeControls(CONTROL_FWD, TRUE, FALSE);
                            llInstantMessage(llGetOwner(), "{{nonce}} taken " + (string)llGetPermissionsKey());
                        }
                    }
                    control(key agentId, integer held, integer edges)
                    {
                        if (edges & CONTROL_FWD)
                        {
                            llInstantMessage(llGetOwner(), "{{nonce}} input " + (string)(held & CONTROL_FWD) + " " + (string)(agentId == (key)"{{recipient.Avatar.Id:D}}"));
                        }
                    }
                }
                """;
            var (compiled, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, itemId, source, true, token);
            if (compiled.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("ScriptControlsCompilationUnconfirmed");
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var phase = "Permission";
            try
            {
                ScriptPermissionRequest? request = null;
                await foreach (var prompt in questions.ReadAllAsync(stop.Token))
                {
                    if (prompt.Request.ObjectId == objectId && prompt.Request.ItemId == itemId)
                    {
                        request = prompt.Request;
                        break;
                    }
                }
                if (request is null || request.Requested != ScriptPermissions.TakeControls || request.ExperienceId != Guid.Empty)
                {
                    throw new LiveCheckException("ScriptControlsPermissionMismatch");
                }
                await recipient.Scripts.AnswerPermissionsAsync(request.Id, ScriptPermissions.TakeControls, stop.Token);
                phase = "Take";
                await ReadChangeAsync(changes, true, stop.Token);
                var expected = nonce + " taken " + recipient.Avatar.Id.ToString("D");
                var confirmed = false;
                phase = "GrantReadback";
                await foreach (var message in messages.ReadAllAsync(stop.Token))
                {
                    if (message.ObjectId == objectId && message.OwnerId == owner.Avatar.Id && message.Text == expected)
                    {
                        confirmed = true;
                        break;
                    }
                }
                if (confirmed == false)
                {
                    throw new LiveCheckException("ScriptControlsGrantUnconfirmed");
                }
                // llInstantMessage sleeps the script for two seconds after sending the grant marker.
                await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
                await recipient.Movement.PulseAsync(MovementControls.Forward, TimeSpan.FromSeconds(3), stop.Token);
                phase = "InputPress";
                await ReadInputAsync(messages, objectId, owner.Avatar.Id, nonce + " input 1 1", stop.Token);
                phase = "InputRelease";
                await ReadInputAsync(messages, objectId, owner.Avatar.Id, nonce + " input 0 1", stop.Token);
                phase = "ReleaseKeys";
                await recipient.Scripts.RequestControlReleaseAsync(stop.Token);
                await ReadChangeAsync(changes, false, stop.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "script-controls", code = "ExplicitGrantTakeInputPressReleaseAndPeerReleaseConfirmed" }));
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ScriptControls" + phase + "Timeout");
            }
        }

        private static async Task ReadInputAsync(EventSubscription<ObjectInstantMessageEvent> messages, Guid objectId, Guid ownerId, string expected, CancellationToken token)
        {
            var prefix = expected[..(expected.LastIndexOf(" input ", StringComparison.Ordinal) + " input ".Length)];
            await foreach (var message in messages.ReadAllAsync(token))
            {
                if (message.ObjectId == objectId && message.OwnerId == ownerId && message.Text.StartsWith(prefix, StringComparison.Ordinal) == true)
                {
                    var fields = message.Text[prefix.Length..].Split(' ');
                    if (fields.Length == 2 && int.TryParse(fields[0], out var held) == true && int.TryParse(fields[1], out var recipientMatches) == true)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(new { kind = "script-control-input", held, recipientMatches }));
                        if (recipientMatches != 1)
                        {
                            throw new LiveCheckException("ScriptControlInputRecipientMismatch");
                        }
                    }
                }
                if (message.ObjectId == objectId && message.OwnerId == ownerId && message.Text == expected)
                {
                    return;
                }
            }
            throw new LiveCheckException("ScriptControlInputObservationEnded");
        }

        private static async Task ReadChangeAsync(EventSubscription<ScriptControlsChangedEvent> changes, bool take, CancellationToken token)
        {
            await foreach (var message in changes.ReadAllAsync(token))
            {
                if (message.Changes.Any(change => change.TakeControls == take && (change.Controls & 1) != 0 && change.PassToAgent == false) == true)
                {
                    return;
                }
            }
            throw new LiveCheckException("ScriptControlsObservationEnded");
        }
    }
}

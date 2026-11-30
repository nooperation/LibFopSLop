using System.Text;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ScriptDialogChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient recipient, Guid objectId, CancellationToken token)
        {
            using var dialogs = recipient.Subscribe<ScriptDialogRequestEvent>();
            using var messages = owner.Subscribe<ObjectInstantMessageEvent>();
            var script = await ObjectScriptChecks.RunAsync(owner, objectId, token);
            var nonce = $"LibFopSLop dialog {Guid.NewGuid():N}";
            var source = $$"""
                integer channel = -19385721;
                integer stage = 0;
                default
                {
                    state_entry()
                    {
                        llListen(channel, "", "{{recipient.Avatar.Id:D}}", "");
                        llListen(-19385722, "", "{{recipient.Avatar.Id:D}}", "");
                        llDialog("{{recipient.Avatar.Id:D}}", "{{nonce}}", ["Skip", "Choose"], channel);
                    }
                    listen(integer receivedChannel, string name, key id, string text)
                    {
                        llInstantMessage(llGetOwner(), "{{nonce}} " + (string)stage + " " + (string)id + " [" + llStringToBase64(text) + "]");
                        stage++;
                        if (stage < 3)
                        {
                            llTextBox("{{recipient.Avatar.Id:D}}", "{{nonce}} textbox " + (string)stage, channel);
                        }
                    }
                }
                """;
            var (compilation, compiledState) = await ObjectScriptChecks.UploadAndObserveAsync(owner, objectId, script.Details.Item.Id, source, true, token);
            if (compilation.Compiled != true || compiledState.Running != true)
            {
                throw new LiveCheckException("ScriptDialogCompilationUnconfirmed");
            }

            var responses = new[] { "Choose", "Text \u20ac +", "" };
            for (var phase = 0; phase < responses.Length; phase++)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    var request = await ReadDialogAsync(dialogs, objectId, nonce, stop.Token);
                    if (request.Channel != -19385721 || request.IsTextBox != (phase != 0))
                    {
                        throw new LiveCheckException("ScriptDialogPromptMismatch");
                    }
                    if (phase == 0)
                    {
                        if (request.Buttons.Count != 2 || request.Buttons[1] != responses[phase])
                        {
                            throw new LiveCheckException("ScriptDialogButtonOrderMismatch");
                        }
                        await recipient.Scripts.ReplyDialogAsync(request.Id, 1, stop.Token);
                    }
                    else
                    {
                        await recipient.Scripts.SubmitTextAsync(request.Id, responses[phase], stop.Token);
                    }

                    var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(responses[phase]));
                    var expected = $"{nonce} {phase} {recipient.Avatar.Id:D} [{encoded}]";
                    var confirmed = false;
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
                        throw new LiveCheckException("ScriptDialogObserverEnded");
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "script-dialog",
                        code = phase switch
                        {
                            0 => "ScriptConfirmedButtonChoiceAndRecipient",
                            1 => "ScriptConfirmedUnicodeTextAndRecipient",
                            _ => "ScriptConfirmedEmptyTextAndRecipient",
                        },
                        objectId,
                    }));
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
                {
                    throw new LiveCheckException("ScriptDialogWorkflowTimeout");
                }
            }

            // The viewer's chat bar sends negative-channel chat as ScriptDialogReply with ObjectID=agent
            // (llfloaterimnearbychat.cpp:975-990); a script listen on that channel proves the server routed it.
            using var channelDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var channelStop = CancellationTokenSource.CreateLinkedTokenSource(token, channelDeadline.Token);
            try
            {
                var text = "LibFopSLop channel " + nonce;
                await recipient.Chat.SendNearbyAsync(text, NearbyChatKind.Normal, -19385722, channelStop.Token);
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
                var expected = $"{nonce} 3 {recipient.Avatar.Id:D} [{encoded}]";
                var confirmed = false;
                await foreach (var message in messages.ReadAllAsync(channelStop.Token))
                {
                    if (message.ObjectId == objectId && message.OwnerId == owner.Avatar.Id && message.Text == expected)
                    {
                        confirmed = true;
                        break;
                    }
                }
                if (confirmed == false)
                {
                    throw new LiveCheckException("ScriptDialogNegativeChannelObserverEnded");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "script-dialog",
                    code = "ScriptConfirmedNegativeChannelChat",
                    objectId,
                }));
            }
            catch (OperationCanceledException) when (channelDeadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ScriptDialogNegativeChannelTimeout");
            }
        }

        private static async Task<ScriptDialogRequest> ReadDialogAsync(EventSubscription<ScriptDialogRequestEvent> dialogs, Guid objectId, string nonce, CancellationToken token)
        {
            await foreach (var prompt in dialogs.ReadAllAsync(token))
            {
                if (prompt.Request.ObjectId == objectId && prompt.Request.Message.StartsWith(nonce, StringComparison.Ordinal) == true)
                {
                    return prompt.Request;
                }
            }
            throw new LiveCheckException("ScriptDialogRequestStreamEnded");
        }
    }
}

using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Creates a temporary scripted object in the sandbox that sends a script dialog and a text box
    /// to another smoke account. It stays alive until the GUI test answers, so a real viewer can be
    /// driven against it with UI Automation.
    /// </summary>
    internal static class GuiScriptFixtureChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, string targetUsername, CancellationToken token)
        {
            var target = await ResolveTargetAsync(owner, targetUsername, token);
            var nonce = Guid.NewGuid().ToString("N");
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var position = location.Position + new Vector3(2, 0, 0);
            Guid? objectId = null;
            InventoryItem? script = null;
            try
            {
                var created = await owner.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = position + new Vector3(0, 0, 2),
                }, token);
                objectId = created.Id;
                await owner.Objects.SetNameAsync(created.Id, "LibFopSLop GUI fixture " + nonce[..8], token);

                var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
                var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10)
                    ?? throw new LiveCheckException("ScriptsFolderMissing");
                script = await owner.Inventory.CreateScriptAsync(folder.Id, "GUI fixture " + nonce, "Script dialog UI fixture.", token);
                var source = BuildSource(target.AgentId, nonce);
                var compiled = await owner.Inventory.UploadScriptAsync(script.Id, source, token);
                if (compiled.Compiled != true)
                {
                    throw new LiveCheckException("GuiScriptFixtureCompileFailed");
                }

                var inserted = await owner.Objects.InsertScriptAsync(created.Id, script.Id, running: true, token);
                if (inserted.State?.Running != true)
                {
                    throw new LiveCheckException("GuiScriptFixtureNotRunning");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-script-fixture",
                    code = "Ready",
                    objectId = created.Id,
                    target = target.AgentId,
                    targetName = targetUsername,
                    nonce,
                }));

                using var messages = owner.Subscribe<ObjectInstantMessageEvent>(capacity: 512);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(8));
                try
                {
                    await foreach (var message in messages.ReadAllAsync(deadline.Token))
                    {
                        if (message.ObjectId == created.Id
                            && message.Text.Contains(nonce, StringComparison.Ordinal)
                            && message.Text.StartsWith("done ", StringComparison.Ordinal))
                        {
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "gui-script-fixture",
                                code = "GuiConfirmedButtonAndTextbox",
                                objectId = created.Id,
                                message = message.Text,
                            }));
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "gui-script-fixture",
                        code = "GuiDidNotAnswerInTime",
                        objectId = created.Id,
                    }));
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                if (objectId is { } id)
                {
                    try
                    {
                        if (owner.Objects.GetObserved().Any(item => item.Id == id))
                        {
                            await owner.Objects.DeleteAsync(id, cleanup.Token);
                        }
                    }
                    catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
                    {
                        // A cleanup failure is reported by the harness's normal object cleanup if it reappears.
                    }
                }

                if (script is { } item)
                {
                    try
                    {
                        await owner.Inventory.TrashItemAsync(item.Id, cleanup.Token);
                        await owner.Inventory.DeleteTrashedItemAsync(item.Id, cleanup.Token);
                    }
                    catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
                    {
                    }
                }
            }
        }

        private static async Task<AvatarDisplayName> ResolveTargetAsync(SecondLifeClient owner, string username, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(username);
            var legacyFirst = username.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var result = await owner.Names.SearchAsync(username, token);
            var match = result.Matches.FirstOrDefault(candidate =>
                string.Equals(candidate.Username, username, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.Username, legacyFirst, StringComparison.OrdinalIgnoreCase))
                ?? result.Matches.FirstOrDefault();
            return match ?? throw new LiveCheckException("GuiScriptFixtureTargetUnavailable");
        }

        private static string BuildSource(Guid target, string nonce)
        {
            return $$"""
                integer channel = -19385731;
                integer stage = 0;
                key target = "{{target:D}}";
                string nonce = "{{nonce}}";

                default
                {
                    state_entry()
                    {
                        llListen(channel, "", NULL_KEY, "");
                        llSetTimerEvent(2.0);
                    }

                    timer()
                    {
                        if (stage == 0 && llGetAgentSize(target) != ZERO_VECTOR)
                        {
                            llSetTimerEvent(0.0);
                            llDialog(target, "LibFopSLop GUI dialog " + nonce, ["Skip", "Choose"], channel);
                        }
                    }

                    listen(integer receivedChannel, string name, key id, string text)
                    {
                        if (stage == 0)
                        {
                            stage = 1;
                            llTextBox(target, "LibFopSLop GUI textbox " + nonce, channel);
                        }
                        else if (stage == 1)
                        {
                            stage = 2;
                            llSetTimerEvent(0.0);
                            llInstantMessage(llGetOwner(), "done " + nonce + " [" + llStringToBase64(text) + "]");
                        }
                    }
                }
                """;
        }
    }
}

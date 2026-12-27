using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Rezzes a temporary object, owned by the first account, whose script says a nonce on DEBUG_CHANNEL every few seconds
    /// and then deletes itself (llDie) after a few minutes. It outlives this session so a viewer logged in afterwards can be
    /// checked: as the owner, errors go to Script Debug with the error icon; as anyone else, they are dropped.
    /// </summary>
    internal static class GuiDebugChatFixtureChecks
    {
        private const int LifetimeSeconds = 420;

        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            var nonce = Guid.NewGuid().ToString("N")[..8];
            var location = owner.Avatar.Location ?? throw new LiveCheckException("AvatarPositionUnavailable");
            var position = location.Position + new Vector3(2, 0, 0);
            InventoryItem? script = null;
            try
            {
                var created = await owner.Objects.CreateAsync(new ObjectCreation(position - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = position + new Vector3(0, 0, 2),
                }, token);
                await owner.Objects.SetNameAsync(created.Id, "LibFopSLop debug fixture " + nonce, token);

                var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
                var folder = skeleton.Folders.FirstOrDefault(candidate => candidate.PreferredType == 10)
                    ?? throw new LiveCheckException("ScriptsFolderMissing");
                script = await owner.Inventory.CreateScriptAsync(folder.Id, "Debug fixture " + nonce, "Script debug UI fixture.", token);
                var compiled = await owner.Inventory.UploadScriptAsync(script.Id, BuildSource(nonce), token);
                if (compiled.Compiled != true)
                {
                    throw new LiveCheckException("GuiDebugChatFixtureCompileFailed");
                }

                var inserted = await owner.Objects.InsertScriptAsync(created.Id, script.Id, running: true, token);
                if (inserted.State?.Running != true)
                {
                    throw new LiveCheckException("GuiDebugChatFixtureNotRunning");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-debug-chat-fixture",
                    code = "Ready",
                    objectId = created.Id,
                    position = created.Position is { } at ? new[] { at.X, at.Y, at.Z } : null,
                    nonce,
                    lifetimeSeconds = LifetimeSeconds,
                }));
            }
            finally
            {
                if (script is { } item)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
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

        private static string BuildSource(string nonce)
        {
            return $$"""
                integer count = 0;

                default
                {
                    state_entry()
                    {
                        llSetTimerEvent(4.0);
                    }

                    timer()
                    {
                        count += 1;
                        if (count * 4 >= {{LifetimeSeconds}})
                        {
                            llDie();
                        }

                        llSay(DEBUG_CHANNEL, "debug fixture {{nonce}} " + (string)count);
                    }
                }
                """;
        }
    }
}

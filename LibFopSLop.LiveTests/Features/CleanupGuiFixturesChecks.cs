using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>Removes world objects and attachments left by the focused GUI Library checks.</summary>
    internal static class CleanupGuiFixturesChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient second, CancellationToken token)
        {
            foreach (var client in new[] { first, second })
            {
                foreach (var observed in client.Objects.GetObserved().ToArray())
                {
                    try
                    {
                        var properties = await client.Objects.GetPropertiesAsync(observed.Id, token).ConfigureAwait(false);
                        if (observed.ParentLocalId != 0)
                        {
                            if (properties.Name.Contains("Basic Chair", StringComparison.OrdinalIgnoreCase))
                            {
                                await client.Objects.DetachAttachmentAsync(observed.Id, token).ConfigureAwait(false);
                                Console.WriteLine(JsonSerializer.Serialize(new
                                {
                                    kind = "cleanup-gui-fixtures",
                                    code = "AttachmentDetached",
                                    agent = client.Avatar.Id,
                                    objectId = observed.Id,
                                    name = properties.Name,
                                }));
                            }
                        }
                        else if (properties.OwnerId == client.Avatar.Id
                            && (properties.Name.StartsWith("Horse (Sculpt Prim Example)", StringComparison.OrdinalIgnoreCase)
                                || properties.Name.Contains("Basic Chair", StringComparison.OrdinalIgnoreCase)))
                        {
                            await client.Objects.DeleteAsync(observed.Id, token).ConfigureAwait(false);
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                kind = "cleanup-gui-fixtures",
                                code = "ObjectDeleted",
                                agent = client.Avatar.Id,
                                objectId = observed.Id,
                                name = properties.Name,
                            }));
                        }
                    }
                    catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
                    {
                    }
                }
            }
        }
    }
}

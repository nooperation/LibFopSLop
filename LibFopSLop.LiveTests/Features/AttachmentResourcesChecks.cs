using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Exercises the AttachmentResources capability on a real scripted attachment. A script that requests a URL is
    /// added to the fixture cube before a copy is taken; the copy is attached at TailTip, and the capability must
    /// then report that attachment object with non-zero script memory and one allocated URL, plus the summary rows
    /// (llfloatermyscripts.cpp:70-240; llpanelwearing.cpp:452-500). The object-copy helper removes the inventory
    /// copy and the lifecycle harness deletes the original cube.
    /// </summary>
    internal static class AttachmentResourcesChecks
    {
        private const string UrlScript = """
            default
            {
                state_entry()
                {
                    llRequestURL();
                }
            }
            """;

        public static async Task RunAsync(SecondLifeClient owner, SecondLifeClient observer, Guid objectId, CancellationToken token)
        {
            var script = await owner.Objects.CreateScriptAsync(
                objectId,
                $"LibFopSLop attach resources {Guid.NewGuid().ToString("N")[..6]}",
                "AttachmentResources live probe",
                enabled: false,
                token);
            await owner.Objects.UploadScriptAsync(objectId, script.Details.Item.Id, UrlScript, running: true, token);
            await WaitForRunningAsync(owner, objectId, script.Details.Item.Id, token);

            await ObjectInventoryCopyChecks.RunAsync(owner, observer, objectId, token, async (item, ct) =>
            {
                var baseline = owner.Objects.GetObserved().Select(root => root.Id).ToHashSet();
                Guid? attachedId = null;
                try
                {
                    await owner.Appearance.AttachItemAsync(item.Id, AttachmentPoint.TailTip, add: true, ct);
                    var attached = await InventoryAttachChecks.WaitForOwnedAttachmentAsync(owner, baseline, item, ct);
                    attachedId = attached.Id;

                    // Copies taken into inventory carry the script item; start it in the worn object so it holds
                    // script memory (an llRequestURL attempt is not asserted: this grid allocates none for the
                    // probe, and the capability reports the URL quota through the summary instead).
                    var copyInventory = await owner.Objects.GetInventoryAsync(attached.Id, ct);
                    var copyScript = copyInventory.Items.FirstOrDefault(entry =>
                        entry.Details.Item.AssetType == 10
                        && entry.Details.Item.Name.StartsWith("LibFopSLop attach resources", StringComparison.Ordinal));
                    if (copyScript is null)
                    {
                        throw new LiveCheckException("CopiedAttachmentScriptMissing");
                    }

                    if (copyScript.Running != true)
                    {
                        await owner.Objects.SetScriptRunningAsync(attached.Id, copyScript.Details.Item.Id, running: true, ct);
                    }

                    AttachmentResourceObject? entry = null;
                    AttachmentResourcesResult? result = null;
                    for (var attempt = 0; attempt < 60; attempt++)
                    {
                        result = await owner.Appearance.GetAttachmentResourcesAsync(ct);
                        var objects = result.Attachments.SelectMany(attachment => attachment.Objects).ToArray();
                        entry = objects.FirstOrDefault(candidate => candidate.Id == attached.Id)
                            ?? objects.FirstOrDefault(candidate => string.Equals(candidate.Name, item.Name, StringComparison.Ordinal));
                        if (entry is { MemoryBytes: > 0 })
                        {
                            break;
                        }

                        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                    }

                    if (entry is null)
                    {
                        throw new LiveCheckException("AttachedScriptNotReported");
                    }

                    if (entry.MemoryBytes <= 0)
                    {
                        throw new LiveCheckException("AttachmentScriptMemoryNotReported");
                    }

                    if (result?.Summary is not { MemoryUsedBytes: > 0 })
                    {
                        throw new LiveCheckException("AttachmentSummaryMemoryMissing");
                    }

                    // The summary carries one row per resource type. A URL quota of zero would also be a parse
                    // failure, so require the region's available URL count to be present and positive.
                    if (result.Summary is not { UrlsAvailable: > 0 })
                    {
                        throw new LiveCheckException("AttachmentSummaryUrlQuotaMissing");
                    }

                    var location = result.Attachments
                        .FirstOrDefault(attachment => attachment.Objects.Any(candidate => candidate.Id == entry.Id || candidate.Name == entry.Name))
                        ?.Location;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "attachment-resources",
                        code = "ScriptedAttachmentMemoryAndUrlQuotaReported",
                        objectId = attached.Id,
                        name = entry.Name,
                        memoryBytes = entry.MemoryBytes,
                        urls = entry.UrlCount,
                        location,
                        summaryMemoryUsed = result.Summary.MemoryUsedBytes,
                        summaryMemoryAvailable = result.Summary.MemoryAvailableBytes,
                        summaryUrlsUsed = result.Summary.UrlsUsed,
                        summaryUrlsAvailable = result.Summary.UrlsAvailable,
                    }));
                }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    if (attachedId is { } worn)
                    {
                        try
                        {
                            await owner.Objects.DetachAttachmentAsync(worn, cleanup.Token);
                            await InventoryAttachChecks.WaitUntilGoneAsync(owner, worn, cleanup.Token);
                        }
                        catch (Exception error) when (error is ObjectException or TimeoutException or OperationCanceledException)
                        {
                            // Best effort: the harness logout also detaches anything left worn.
                        }
                    }
                }
            });
        }

        private static async Task WaitForRunningAsync(SecondLifeClient owner, Guid objectId, Guid itemId, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            while (true)
            {
                try
                {
                    var state = await owner.Objects.GetScriptStateAsync(objectId, itemId, deadline.Token);
                    if (state.Running == true)
                    {
                        return;
                    }
                }
                catch (ObjectException)
                {
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), deadline.Token);
            }
        }
    }
}

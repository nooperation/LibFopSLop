using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// Sends a real group notice with an inventory attachment from the first smoke account. A GUI
    /// signed in as the second account can then open the notice and accept the resulting offer.
    /// </summary>
    internal static class GuiGroupNoticeFixtureChecks
    {
        public static async Task RunAsync(SecondLifeClient owner, CancellationToken token)
        {
            GroupMembershipEvent? group = null;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (DateTimeOffset.UtcNow < deadline && group is null)
            {
                group = owner.Groups.Memberships.FirstOrDefault(membership =>
                    membership.Name.Contains("Bad Coders", StringComparison.OrdinalIgnoreCase));
                if (group is null)
                {
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
            }

            if (group is null)
            {
                throw new LiveCheckException("GuiGroupNoticeFixtureGroupMissing");
            }

            var skeleton = owner.Inventory.GetSkeleton() ?? throw new LiveCheckException("PersonalInventorySkeletonMissing");
            var notecards = skeleton.Folders.FirstOrDefault(folder => folder.PreferredType == 7);
            if (notecards is null)
            {
                throw new LiveCheckException("NotecardsFolderMissing");
            }

            var nonce = Guid.NewGuid().ToString("N");
            var subject = "GUI notice " + nonce[..8];
            var item = await owner.Inventory.CreateNotecardAsync(notecards.Id, "GUI notice attachment " + nonce, "Group notice attachment fixture.", token);
            try
            {
                await owner.Inventory.SaveNotecardAsync(item.Id, "Attachment body " + nonce, token);
                await owner.Groups.SendNoticeAsync(group.GroupId, subject, "Fixture notice body " + nonce, item.Id, token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-group-notice-fixture",
                    code = "Ready",
                    group = group.GroupId,
                    groupName = group.Name,
                    subject,
                    itemId = item.Id,
                    nonce,
                }));

                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromMinutes(8));
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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
}

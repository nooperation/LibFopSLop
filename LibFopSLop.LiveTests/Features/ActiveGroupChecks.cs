using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.LiveTests.Features
{
    internal static class ActiveGroupChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            while (client.Groups.Memberships.Count == 0)
            {
                if (deadline.IsCancellationRequested)
                {
                    throw new LiveCheckException("NoGroupMembershipForActiveGroupProbe");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested == false)
                {
                    throw new LiveCheckException("NoGroupMembershipForActiveGroupProbe");
                }
            }

            var previous = client.Groups.ActiveGroup?.GroupId ?? Guid.Empty;
            var membership = client.Groups.Memberships
                .FirstOrDefault(candidate => candidate.GroupId != previous && candidate.GroupId != Guid.Empty)
                ?? throw new LiveCheckException("NoGroupMembershipForActiveGroupProbe");
            using var active = client.Subscribe<ActiveGroupEvent>();
            await using var reader = active.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await client.Groups.ActivateAsync(membership.GroupId, token).ConfigureAwait(false);
                var selected = await ReadAsync(reader, update => update.GroupId == membership.GroupId, token).ConfigureAwait(false);
                if (client.Groups.ActiveGroup is not { } current || current.GroupId != membership.GroupId)
                {
                    throw new LiveCheckException("ActiveGroupSetReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "active-group",
                    code = "GroupActivated",
                    groupId = selected.GroupId,
                    selected.GroupName,
                }));

                await client.Groups.ActivateAsync(Guid.Empty, token).ConfigureAwait(false);
                await ReadAsync(reader, update => update.GroupId == Guid.Empty, token).ConfigureAwait(false);
                if (client.Groups.ActiveGroup is not null)
                {
                    throw new LiveCheckException("ActiveGroupNoneReadbackMismatch");
                }

                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "active-group",
                    code = "NoneActivated",
                }));
            }
            finally
            {
                if (previous != Guid.Empty)
                {
                    using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    try
                    {
                        await client.Groups.ActivateAsync(previous, restore.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Restoring the prior active group is best effort.
                    }
                }
            }
        }

        private static async Task<ActiveGroupEvent> ReadAsync(
            IAsyncEnumerator<ActiveGroupEvent> reader,
            Func<ActiveGroupEvent, bool> predicate,
            CancellationToken token)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                while (await reader.MoveNextAsync().ConfigureAwait(false))
                {
                    if (predicate(reader.Current))
                    {
                        return reader.Current;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ActiveGroupReplyTimeout");
            }

            throw new LiveCheckException("ActiveGroupReplyMissing");
        }
    }
}

using System.Numerics;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests.Features
{
    internal sealed class LiveCheckException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    internal static class ObjectLifecycleChecks
    {
        public static async Task RunAsync(SecondLifeClient first, SecondLifeClient observer, EventSubscription<AvatarPositionEvent> positions, CancellationToken token,
            Func<Guid, CancellationToken, Task>? experiment = null)
        {
            await using var positionReader = positions.ReadAllAsync(token).GetAsyncEnumerator(token);
            if (await positionReader.MoveNextAsync() == false)
            {
                throw new LiveCheckException("AvatarPositionUnavailable");
            }

            var avatarPosition = positionReader.Current.Position;
            var rezPosition = avatarPosition + new Vector3(2, 0, 0);
            // The experiment can take a minute while the observer queue is not drained; the region's
            // unrelated object traffic must not exhaust the subscription before the cleanup event.
            using var changes = observer.Subscribe<ObjectChangedEvent>(capacity: 8192);
            using var observationToken = CancellationTokenSource.CreateLinkedTokenSource(token);
            await using var observedChanges = changes.ReadAllAsync(observationToken.Token).GetAsyncEnumerator(observationToken.Token);
            var baseline = first.Objects.GetObserved().Select(item => item.Id).ToHashSet();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "object-check",
                code = "SceneBaseline",
                objects = baseline.Count,
                observerObjects = observer.Objects.GetObserved().Count,
                position = rezPosition.ToString()
            }));
            Guid? createdId = null;
            try
            {
                var created = await first.Objects.CreateAsync(new ObjectCreation(rezPosition - new Vector3(0, 0, 10))
                {
                    Placement = ObjectPlacement.Raycast,
                    RayStart = rezPosition + new Vector3(0, 0, 2),
                }, token);
                createdId = created.Id;
                Write("CreatedAndOwnershipConfirmed", created.Id);
                await ExpectAsync(observedChanges, created.Id, update => update.Change != SceneChange.Removed, observationToken, token);
                var observerProperties = await observer.Objects.GetPropertiesAsync(created.Id, token);
                if (observerProperties.OwnerId != first.Avatar.Id || observerProperties.CreatorId != first.Avatar.Id)
                {
                    throw new LiveCheckException("ObserverObjectOwnershipMismatch");
                }

                Write("ObserverConfirmedCreation", created.Id);
                var name = $"LibFopSLop live {Guid.NewGuid():N}";
                await first.Objects.SetNameAsync(created.Id, name, token);
                observerProperties = await observer.Objects.GetPropertiesAsync(created.Id, token);
                if (observerProperties.Name != name)
                {
                    throw new LiveCheckException("ObserverObjectNameMismatch");
                }

                Write("NameReadbackConfirmedByBothBots", created.Id);
                const string Description = "Temporary headless object lifecycle verification.";
                await first.Objects.SetDescriptionAsync(created.Id, Description, token);
                observerProperties = await observer.Objects.GetPropertiesAsync(created.Id, token);
                if (observerProperties.Description != Description)
                {
                    throw new LiveCheckException("ObserverObjectDescriptionMismatch");
                }

                Write("DescriptionReadbackConfirmedByBothBots", created.Id);
                if (experiment is not null)
                {
                    await experiment(created.Id, token);
                }

                // An experiment may legitimately hand the object to another avatar (for example a purchase) and remove it there.
                if (first.Objects.GetObserved().Any(item => item.Id == created.Id) == false)
                {
                    Write("ObjectRemovedByExperiment", created.Id);
                    createdId = null;
                }
                else
                {
                    await first.Objects.DeleteAsync(created.Id, token);
                    await ExpectAsync(observedChanges, created.Id, update => update.Change == SceneChange.Removed, observationToken, token);
                    Write("RemovalConfirmedByBothBots", created.Id);
                    if (await IsTrashItemObservedAsync(first, name, token) == false)
                    {
                        throw new LiveCheckException("DeleteTrashItemNotObserved");
                    }

                    Write("TrashItemObserved", created.Id);
                    createdId = null;
                }
            }
            finally
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var candidates = first.Objects.GetObserved().Where(item => createdId == item.Id
                    || (baseline.Contains(item.Id) == false
                        && (item.Flags & ObjectFlags.CreateSelected) != 0
                        && item.Position is { } position && Vector3.DistanceSquared(position, rezPosition) <= 25)).ToArray();
                foreach (var candidate in candidates)
                {
                    if (first.Objects.GetObserved().Any(item => item.Id == candidate.Id) == false)
                    {
                        continue;
                    }

                    try
                    {
                        var properties = await first.Objects.GetPropertiesAsync(candidate.Id, cleanup.Token);
                        if (properties.OwnerId != first.Avatar.Id || properties.CreatorId != first.Avatar.Id)
                        {
                            throw new LiveCheckException("CleanupObjectOwnershipMismatch");
                        }

                        await first.Objects.DeleteAsync(candidate.Id, cleanup.Token);
                        Write("CleanupRemovalConfirmed", candidate.Id);
                    }
                    catch (ObjectException error)
                    {
                        Write($"CleanupFailed:{error.Code}", candidate.Id);
                        throw;
                    }
                }
            }
        }

        private static async Task ExpectAsync(IAsyncEnumerator<ObjectChangedEvent> reader, Guid id, Func<ObjectChangedEvent, bool> matches,
            CancellationTokenSource observationToken, CancellationToken token)
        {
            observationToken.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                while (await reader.MoveNextAsync())
                {
                    if (reader.Current.Object.Id == id && matches(reader.Current) == true)
                    {
                        return;
                    }
                }

                throw new LiveCheckException("ObserverObjectEventMissing");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                throw new LiveCheckException("ObserverObjectEventTimeout");
            }
            catch (InvalidOperationException)
            {
                // The bounded subscription closed after falling behind; report a check failure, not a process crash.
                throw new LiveCheckException("ObserverSubscriptionFellBehind");
            }
            finally
            {
                observationToken.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        private static async Task<bool> IsTrashItemObservedAsync(SecondLifeClient client, string name, CancellationToken token)
        {
            var skeleton = client.Inventory.GetSkeleton(InventorySource.Personal);
            var trash = skeleton?.Folders.FirstOrDefault(folder => folder.PreferredType == 14 && folder.ParentId == skeleton.RootId);
            if (trash is null)
            {
                return false;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                while (true)
                {
                    try
                    {
                        var contents = await client.Inventory.FetchFolderAsync(trash.Id, InventorySource.Personal, 1, deadline.Token);
                        if (contents.Items.Any(item => item.Name == name) == true)
                        {
                            return true;
                        }

                        foreach (var folder in contents.Folders)
                        {
                            if (folder.Id == trash.Id)
                            {
                                continue;
                            }

                            var child = await client.Inventory.FetchFolderAsync(folder.Id, InventorySource.Personal, deadline.Token);
                            if (child.Items.Any(item => item.Name == name) == true)
                            {
                                return true;
                            }
                        }
                    }
                    catch (RegionException)
                    {
                    }
                    catch (GridException)
                    {
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(500), deadline.Token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested == false)
            {
                return false;
            }
        }

        private static void Write(string code, Guid id)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "object-check", code, objectId = id }));
        }
    }
}

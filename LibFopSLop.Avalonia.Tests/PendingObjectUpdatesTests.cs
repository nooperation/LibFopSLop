using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PendingObjectUpdatesTests
{
    [Fact]
    public void AttachmentsAndNearbyObjectsPassTheBackgroundBacklog()
    {
        var queue = new PendingObjectUpdates();
        var background = Change(1);
        var nearby = Change(2);
        var attachment = Change(3);
        queue.Enqueue(background, ObjectUpdatePriority.Background);
        queue.Enqueue(nearby, ObjectUpdatePriority.Nearby);
        queue.Enqueue(attachment, ObjectUpdatePriority.Attachment);

        Assert.Same(attachment, queue.Dequeue());
        Assert.Same(nearby, queue.Dequeue());
        Assert.Same(background, queue.Dequeue());
        Assert.Null(queue.Dequeue());
    }

    [Fact]
    public void ReplacingAndPromotingAnObjectDispatchesOnlyItsLatestUpdate()
    {
        var queue = new PendingObjectUpdates();
        var original = Change(1);
        var latest = original with { Change = SceneChange.Moved };
        var background = Change(2);
        Assert.False(queue.Enqueue(original, ObjectUpdatePriority.Background));
        queue.Enqueue(background, ObjectUpdatePriority.Background);
        Assert.True(queue.Enqueue(latest, ObjectUpdatePriority.Nearby));

        Assert.Equal(2, queue.Count);
        Assert.Same(latest, queue.Dequeue());
        Assert.Same(background, queue.Dequeue());
        Assert.Null(queue.Dequeue());
    }

    [Fact]
    public void SustainedNearbyUpdatesDoNotStarveOlderBackgroundObjects()
    {
        var queue = new PendingObjectUpdates();
        var oldest = Change(1);
        var next = Change(2);
        queue.Enqueue(oldest, ObjectUpdatePriority.Background);
        queue.Enqueue(next, ObjectUpdatePriority.Background);
        var nearby = Enumerable.Range(3, 16).Select(id => Change((uint)id)).ToArray();
        foreach (var change in nearby)
        {
            queue.Enqueue(change, ObjectUpdatePriority.Nearby);
        }

        var dispatched = Enumerable.Range(0, 18).Select(_ => queue.Dequeue()).ToArray();
        Assert.Same(oldest, dispatched[8]);
        Assert.Same(next, dispatched[17]);
        Assert.Equal(nearby, dispatched.Where(change => change != oldest && change != next));
    }

    [Fact]
    public void RegionResetDiscardsAllPendingUpdates()
    {
        var queue = new PendingObjectUpdates();
        var old = Change(1);
        queue.Enqueue(old, ObjectUpdatePriority.Attachment);
        queue.Enqueue(Change(2), ObjectUpdatePriority.Background);
        queue.Clear();

        var current = old with { Change = SceneChange.Updated };
        Assert.False(queue.Enqueue(current, ObjectUpdatePriority.Background));
        Assert.Same(current, queue.Dequeue());
        Assert.Null(queue.Dequeue());
    }

    private static ObjectChangedEvent Change(uint localId) => new(SceneChange.Added,
        new WorldObjectSnapshot(new Guid((int)localId, 0, 0, new byte[8]), 1, localId, 0, null, null, null, default, null));
}

using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ScriptQuestionQueueTests
    {
        [Fact]
        public void OtherPeoplesObjectsAskOneAtATimeTheNewestNext()
        {
            var queue = new ScriptQuestionQueue();
            var (first, second, third) = (Ask(), Ask(), Ask());

            Assert.True(queue.Add(first, isOwn: false));
            Assert.False(queue.Add(second, isOwn: false));
            Assert.False(queue.Add(third, isOwn: false));
            Assert.Null(queue.TakeNext());

            queue.Remove(first.Id);
            Assert.Same(third, queue.TakeNext());
            Assert.Equal(1, queue.WaitingCount);
            Assert.Null(queue.TakeNext());

            queue.Remove(second.Id);
            queue.Remove(third.Id);
            Assert.Null(queue.TakeNext());
            Assert.True(queue.Add(Ask(), isOwn: false));
        }

        [Fact]
        public void OwnObjectsNeitherWaitNorMakeOthersWait()
        {
            var queue = new ScriptQuestionQueue();

            Assert.True(queue.Add(Ask(), isOwn: true));
            Assert.True(queue.Add(Ask(), isOwn: false));
            Assert.True(queue.Add(Ask(), isOwn: true));
            Assert.Equal(0, queue.WaitingCount);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void TakingAllLeavesNoneWaiting(bool toShow, bool nextIsShown)
        {
            var queue = new ScriptQuestionQueue();
            var (first, second) = (Ask(), Ask());
            queue.Add(first, isOwn: false);
            queue.Add(second, isOwn: false);

            Assert.Equal([second], queue.TakeAll(toShow));
            Assert.Equal(0, queue.WaitingCount);

            queue.Remove(first.Id);
            Assert.Equal(nextIsShown, queue.Add(Ask(), isOwn: false));
        }

        private static ScriptPermissionRequest Ask()
        {
            return new ScriptPermissionRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Box", "Some One", ScriptPermissions.TriggerAnimation, Guid.Empty, DateTimeOffset.MaxValue);
        }
    }
}

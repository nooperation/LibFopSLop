using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ScriptQueueTests
    {
        [Theory]
        [InlineData(ObjectScriptAction.CompileMono, "mono")]
        [InlineData(ObjectScriptAction.CompileLsl, "lsl2")]
        [InlineData(ObjectScriptAction.CompileLslLuau, "lsl-luau")]
        [InlineData(ObjectScriptAction.CompileLua, "luau")]
        public void CompileTargetsMatchTheMenuParameters(ObjectScriptAction action, string target)
        {
            Assert.True(MainViewModel.IsCompileAction(action));
            Assert.Equal(target, MainViewModel.CompileTarget(action));
        }

        [Theory]
        [InlineData(ObjectScriptAction.Reset)]
        [InlineData(ObjectScriptAction.Start)]
        [InlineData(ObjectScriptAction.Stop)]
        public void RunAndResetAreNotCompiles(ObjectScriptAction action)
        {
            Assert.False(MainViewModel.IsCompileAction(action));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData(0, false)]
        [InlineData(1, true)]
        [InlineData(0x100, false)]
        [InlineData(0x101, true)]
        public void LuaSourceIsTheLowFlagByte(int? flags, bool lua)
        {
            var item = new InventoryItem(Guid.NewGuid(), Guid.NewGuid(), "script", string.Empty, 10, 10, flags);
            var details = new InventoryItemDetails(item, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
            Assert.Equal(lua, MainViewModel.IsLuaSource(details));
        }

        [Fact]
        public void QueueFinishAppendsDone()
        {
            var queue = new ScriptQueueViewModel("Reset Progress");
            queue.Add("Starting reset of 1 items.");
            Assert.False(queue.Done);
            queue.Finish();
            Assert.True(queue.Done);
            Assert.Equal(["Starting reset of 1 items.", "Done."], queue.Messages);
        }
    }
}

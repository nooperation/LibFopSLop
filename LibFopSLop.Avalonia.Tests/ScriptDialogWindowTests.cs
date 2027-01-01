using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class ScriptDialogWindowTests
    {
        /// <summary>Scripts put "Back" and "Next" first and expect them at the bottom (lltoastnotifypanel.cpp:201).</summary>
        [Fact]
        public void TheFirstButtonsAreAtTheBottom()
        {
            Assert.Equal([[9, 10, 11], [6, 7, 8], [3, 4, 5], [0, 1, 2]], ScriptDialogWindow.RowsFromTheTop(12));
            Assert.Equal([[3], [0, 1, 2]], ScriptDialogWindow.RowsFromTheTop(4));
            Assert.Equal([[0]], ScriptDialogWindow.RowsFromTheTop(1));
            Assert.Empty(ScriptDialogWindow.RowsFromTheTop(0));
        }
    }
}

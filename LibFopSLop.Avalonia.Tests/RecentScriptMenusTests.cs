using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class RecentScriptMenusTests
    {
        private static ScriptDialogRequest Menu(Guid objectId, string message, int channel = -5, params string[] buttons)
        {
            return new ScriptDialogRequest(Guid.NewGuid(), objectId, "Alex", "Resident", "Lamp", message, channel, Guid.Empty, buttons, [], DateTimeOffset.MaxValue);
        }

        [Fact]
        public void TheSameMenuIsListedOnceWithItsNewestChannelFirst()
        {
            var lamp = Guid.NewGuid();
            var recent = new RecentScriptMenus();
            recent.Note(Menu(lamp, "Main", -5, "On", "Off"));
            recent.Note(Menu(lamp, "Colour", -5, "Red"));
            recent.Note(Menu(lamp, "Main", -9, "On", "Off"));
            Assert.Equal(["Main", "Colour"], recent.Menus.Select(static menu => menu.Message));
            Assert.Equal(-9, recent.Menus[0].Channel);
            for (var index = 0; index < 20; index++)
            {
                recent.Note(Menu(Guid.NewGuid(), "Other"));
            }

            Assert.Equal(RecentScriptMenus.Maximum, recent.Menus.Count);
            recent.Note(Menu(lamp, "Main"));
            recent.Forget(lamp);
            Assert.DoesNotContain(recent.Menus, menu => menu.ObjectId == lamp);
        }

        [Theory]
        [InlineData("\n  Main menu \nPage 1", "Lamp — Main menu")]
        [InlineData("", "Lamp")]
        public void AMenuIsNamedByItsObjectAndFirstLine(string message, string expected)
        {
            Assert.Equal(expected, RecentScriptMenus.Describe(Menu(Guid.NewGuid(), message)));
        }

        [Fact]
        public void ALongFirstLineIsCut()
        {
            Assert.True(RecentScriptMenus.Describe(Menu(Guid.NewGuid(), new string('x', 200))).Length <= 70);
        }

        [Fact]
        public void FontsMadeOfPicturesAreNotOffered()
        {
            Assert.Equal(["Arial", "Verdana"], InterfaceFonts.Readable(["Verdana", "Wingdings 2", "arial", "Arial", "Segoe MDL2 Assets", "@MS Gothic", ""]).Select(static name => name == "arial" ? "Arial" : name));
        }
    }
}

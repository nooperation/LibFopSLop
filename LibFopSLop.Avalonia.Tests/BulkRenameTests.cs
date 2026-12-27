using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class BulkRenameTests
    {
        [Theory]
        [InlineData("", "", "", "", "", "Old Chair")]
        [InlineData("Chair ##", "", "", "", "", "Chair 05")]
        [InlineData("", "chair", "Table", "", "", "Old Table")]
        [InlineData("", "", "", "[Red] ", " (new)", "[Red] Old Chair (new)")]
        [InlineData("Seat #", "seat", "Bench", "A ", "", "A Bench 5")]
        [InlineData("", "Old ", "", "", "", "Chair")]
        public void StepsRunInOrder(string newName, string find, string replacement, string before, string after, string expected)
        {
            Assert.Equal(expected, new BulkRename(newName, find, replacement, before, after, FirstNumber: 3).Apply("Old Chair", 2));
        }

        [Fact]
        public void NameWithSpacesAroundItStaysWhenNothingIsAsked()
        {
            Assert.Equal(" Old ", new BulkRename().Apply(" Old ", 0));
        }

        [Fact]
        public void SaysWhatCannotBeUsed()
        {
            Assert.Null(InventoryNames.Problem(new string('a', 63)));
            Assert.NotNull(InventoryNames.Problem(new string('a', 64)));
            Assert.NotNull(InventoryNames.Problem(string.Empty));
            Assert.NotNull(InventoryNames.Problem("a|b"));
            Assert.Contains("С", InventoryNames.Problem("Старый"));
        }

        [Theory]
        [InlineData("café", "cafe")]
        [InlineData("cafe\u0301", "cafe")]
        [InlineData("Größe „M“ – neu…", "Grosse \"M\" - neu...")]
        [InlineData("Łódź Ærø", "Lodz AEro")]
        [InlineData("Сапоги 2", "Сапоги 2")]
        [InlineData("靴", "靴")]
        public void AccentsBecomePlainLetters(string name, string expected)
        {
            Assert.Equal(expected, InventoryNames.Plain(name));
        }
    }
}

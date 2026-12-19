using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using Xunit;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class BlockByNameTests
    {
        [Fact]
        public void DuplicateByNameEntriesAreRefusedWithTheOfficialText()
        {
            IReadOnlyList<ObjectMuteEntry> mutes =
            [
                new(Guid.Empty, "Noisy Sign", ObjectMuteType.ByName, 0),
                new(Guid.NewGuid(), "Other", ObjectMuteType.Object, 0),
            ];

            Assert.Equal("You already have blocked this name.", MutesViewModel.ByNameRefusal(mutes, "Noisy Sign"));
            // Names compare exactly, as LLMuteList's legacy set does.
            Assert.Null(MutesViewModel.ByNameRefusal(mutes, "noisy sign"));
            // An object mute with the same name is not a by-name duplicate.
            Assert.Null(MutesViewModel.ByNameRefusal(mutes, "Other"));
        }

        [Fact]
        public void TheMuteListLimitRefusesNewEntries()
        {
            var mutes = Enumerable.Range(0, MutesViewModel.MuteListLimit)
                .Select(index => new ObjectMuteEntry(Guid.NewGuid(), $"Object {index}", ObjectMuteType.Object, 0))
                .ToArray();

            Assert.Equal(
                "Unable to add new entry to block list because you reached the limit of 1000 entries.",
                MutesViewModel.ByNameRefusal(mutes, "New Name"));
        }
    }
}

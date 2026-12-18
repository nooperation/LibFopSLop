using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class CollisionHistoryTests
    {
        [Fact]
        public void RepeatsUpdateInPlaceAndNewPairsGoToTheFront()
        {
            var history = new CollisionHistory();
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            Assert.NotNull(history.Add(a, MeanCollisionType.Bump, 100, 1f));
            Assert.NotNull(history.Add(b, MeanCollisionType.Bump, 110, 2f));
            Assert.Null(history.Add(a, MeanCollisionType.Bump, 120, 3f));
            Assert.NotNull(history.Add(a, MeanCollisionType.PushObject, 130, 4f));

            Assert.Equal(3, history.Count);
            Assert.Equal((a, MeanCollisionType.PushObject), (history.Entries[0].Perpetrator, history.Entries[0].Type));
            Assert.Equal(b, history.Entries[1].Perpetrator);
            Assert.Equal((120u, 3f), (history.Entries[2].Time, history.Entries[2].Magnitude));
        }

        [Fact]
        public void TheListKeepsTwentyRows()
        {
            var history = new CollisionHistory();
            for (var i = 0; i < 25; i++)
            {
                history.Add(Guid.NewGuid(), MeanCollisionType.Bump, (uint)i, 1f);
            }

            Assert.Equal(CollisionHistory.MaximumRows, history.Count);
            Assert.Equal(24u, history.Entries[0].Time);
        }

        [Fact]
        public void RowsUseTheOfficialTextInSecondLifeTime()
        {
            var history = new CollisionHistory();
            var id = Guid.NewGuid();
            // 2026-07-01 19:04:05 UTC is 12:04:05 Pacific daylight time.
            var entry = history.Add(id, MeanCollisionType.ScriptedObjectCollide, (uint)new DateTimeOffset(2026, 7, 1, 19, 4, 5, TimeSpan.Zero).ToUnixTimeSeconds(), 5f)!;
            history.SetName(id, "Some Resident");

            Assert.Equal("[12:04:05]  Some Resident hit you with a scripted object", CollisionHistory.Describe(entry));
            Assert.Null(CollisionHistory.Describe(new MeanCollisionEntry(id, MeanCollisionType.Invalid, 0, 0)));
        }
    }
}

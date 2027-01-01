using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class LiveLinesTests
    {
        private readonly List<string> _shown = [];
        private readonly Queue<Action> _later = new();
        private readonly LiveLines _lines;

        public LiveLinesTests()
        {
            _lines = new LiveLines(_shown.Add, (action, _) => _later.Enqueue(action));
        }

        [Fact]
        public void WhatArrivesTogetherIsNotLost()
        {
            _lines.Add("one");
            _lines.Add("two");
            _lines.Add("three");
            Assert.Equal(["one"], Said());

            _later.Dequeue()();
            Assert.Equal(["one", "two; three"], Said());

            _later.Dequeue()();
            Assert.Equal(2, _shown.Count);
            _lines.Add("four");
            Assert.Equal("four", Said()[^1]);
        }

        [Fact]
        public void TheSameTextAgainIsAChange()
        {
            _lines.Add("same");
            _later.Dequeue()();
            _lines.Add("same");
            Assert.Equal(["same", "same"], Said());
            Assert.NotEqual(_shown[0], _shown[1]);
        }

        [Fact]
        public void TheSameLineManyTimesIsSaidOnceWithTheNumber()
        {
            _lines.Add("first");
            _lines.Add("ping");
            _lines.Add("ping");
            _lines.Add("ping");
            _lines.Add("other");
            _later.Dequeue()();
            Assert.Equal("ping, 3 times; other", Said()[^1]);
        }

        [Fact]
        public void OfVeryManyTheLastAreSaid()
        {
            _lines.Add("first");
            for (var line = 1; line <= 20; line++)
            {
                _lines.Add($"line {line}");
            }

            _later.Dequeue()();
            Assert.StartsWith("12 lines left out.", _shown[^1]);
            Assert.DoesNotContain("line 12;", _shown[^1]);
            Assert.EndsWith("line 20", Said()[^1]);
        }

        [Fact]
        public void WhatNoLongerHoldsIsNotSaidLater()
        {
            _lines.Add("one");
            _lines.Add("two");
            _lines.Clear();
            _later.Dequeue()();
            Assert.Equal(["one", ""], Said());
        }

        private string[] Said() => [.. _shown.Select(static text => text.TrimEnd('\u200b', '\u200c'))];
    }
}

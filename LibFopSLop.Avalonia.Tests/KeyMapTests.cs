using Avalonia.Input;
using LibFopSLop.Avalonia.Input;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class KeyMapTests
    {
        private const KeyModifiers Ctrl = KeyModifiers.Control;
        private const KeyModifiers Alt = KeyModifiers.Alt;
        private const KeyModifiers Shift = KeyModifiers.Shift;
        private static readonly string[] s_ids = [.. KeyActions.All.Select(static action => action.Id)];

        private static KeyMap With(string id, Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var map = new KeyMap();
            map.Assign(id, new KeyChord(key, modifiers), s_ids);
            return map;
        }

        [Fact]
        public void UsualKeysAreAllDifferentAndAllowed()
        {
            Assert.Equal(KeyActions.All.Count, KeyActions.All.Select(static action => action.Usual).Distinct().Count());
            Assert.Equal(KeyActions.All.Count, s_ids.Distinct().Count());
            Assert.All(KeyActions.All, static action => Assert.Null(KeyMap.IsAllowed(action.Usual!.Value, action.IsHeld)));
        }

        [Theory]
        [InlineData(Key.K, Ctrl | Shift, "Ctrl+Shift+K")]
        [InlineData(Key.D5, Alt, "Alt+5")]
        [InlineData(Key.NumPad5, KeyModifiers.None, "Num 5")]
        [InlineData(Key.Add, KeyModifiers.None, "Num +")]
        [InlineData(Key.OemPlus, Ctrl, "Ctrl+=")]
        [InlineData(Key.OemComma, KeyModifiers.None, ",")]
        [InlineData(Key.F8, KeyModifiers.None, "F8")]
        public void AChordIsWrittenAndReadBack(Key key, KeyModifiers modifiers, string text)
        {
            var chord = new KeyChord(key, modifiers);
            Assert.Equal(text, chord.ToString());
            Assert.True(KeyChord.TryParse(text, out var read));
            Assert.Equal(chord, read);
        }

        [Theory]
        [InlineData("")]
        [InlineData("Ctrl+")]
        [InlineData("Ctrl+Nonsense")]
        public void WhatIsNoChordIsRefused(string text) => Assert.False(KeyChord.TryParse(text, out _));

        [Fact]
        public void AnotherWalkingKeyWorksWithTheModifiersOfTheCamera()
        {
            var map = With("forward", Key.T);
            foreach (var modifiers in new[] { KeyModifiers.None, Shift, Alt, Ctrl | Alt, Ctrl | Alt | Shift })
            {
                // Ctrl+Alt+T has a command, which wins
                var expected = modifiers == (Ctrl | Alt) ? new KeyChord(Key.T, modifiers) : new KeyChord(Key.W, modifiers);
                Assert.Equal(expected, map.Read(new KeyChord(Key.T, modifiers)).Chord);
            }

            Assert.Equal(KeyMeaning.Usual, map.Read(new KeyChord(Key.T, Ctrl)).Meaning);
            Assert.Equal(KeyMeaning.Nothing, map.Read(new KeyChord(Key.W)).Meaning);
            Assert.Equal(KeyMeaning.Usual, map.Read(new KeyChord(Key.W, Ctrl)).Meaning);
            Assert.Equal(KeyMeaning.Usual, map.Read(new KeyChord(Key.Up)).Meaning);
        }

        [Fact]
        public void TheFrenchKeysLeaveNoWalkingKeyDead()
        {
            var map = new KeyMap();
            foreach (var (id, chord) in KeyActions.French)
            {
                map.Assign(id, chord, s_ids);
            }

            Key Usual(Key key) => map.Read(new KeyChord(key)).Chord.Key;
            Assert.Equal([Key.W, Key.A, Key.S, Key.D, Key.Z], new[] { Key.Z, Key.Q, Key.S, Key.D, Key.W }.Select(Usual));
            Assert.Equal(new KeyChord(Key.Q, Shift), map.Read(new KeyChord(Key.A, Shift)).Chord);
            Assert.Equal(new KeyChord(Key.W, Alt), map.Read(new KeyChord(Key.Z, Alt)).Chord);
            // Midnight and the French W do not meet
            Assert.Equal(KeyMeaning.Usual, map.Read(new KeyChord(Key.Z, Ctrl | Shift)).Meaning);
        }

        [Fact]
        public void AKeyTakenFromAnotherActionLeavesItWithoutOne()
        {
            var map = new KeyMap();
            Assert.Equal(["mouselook"], map.Assign("forward", new KeyChord(Key.M), s_ids));
            Assert.Null(map.ChordOf("mouselook"));
            Assert.Equal(new KeyChord(Key.W), map.Read(new KeyChord(Key.M)).Chord);
            Assert.Empty(map.Assign("mouselook", new KeyChord(Key.F9), s_ids));
            Assert.Equal(new KeyChord(Key.M), map.Read(new KeyChord(Key.F9)).Chord);
        }

        [Fact]
        public void TwoActionsCanChangePlaces()
        {
            var map = new KeyMap();
            map.Assign("jump", new KeyChord(Key.Space), s_ids);
            map.Assign("stop", new KeyChord(Key.E), s_ids);
            Assert.Equal(Key.E, map.Read(new KeyChord(Key.Space)).Chord.Key);
            Assert.Equal(Key.Space, map.Read(new KeyChord(Key.E)).Chord.Key);
        }

        [Fact]
        public void AMenuEntryCanHaveAKey()
        {
            const string Id = KeyActions.MenuPrefix + "World/Teleport back";
            var map = new KeyMap();
            map.Assign(Id, new KeyChord(Key.F7), s_ids);
            var result = map.Read(new KeyChord(Key.F7));
            Assert.Equal(KeyMeaning.Command, result.Meaning);
            Assert.Equal("World/Teleport back", result.Action!.Name);
            Assert.Equal(new KeyChord(Key.F7), KeyMap.FromSettings(map.ToSettings()).ChordOf(Id));
        }

        [Fact]
        public void SavedKeysThatMeanNothingAreLeftOut()
        {
            var map = KeyMap.FromSettings(new Dictionary<string, string>
            {
                ["forward"] = "Ctrl+T",
                ["jump"] = "nonsense",
                ["map"] = "Ctrl+C",
                ["no such action"] = "F5",
                ["inventory"] = string.Empty,
                ["search"] = "Ctrl+Shift+F",
            });
            Assert.Equal(["inventory"], map.ToSettings().Keys);
            Assert.Equal(KeyMeaning.Nothing, map.Read(new KeyChord(Key.I, Ctrl)).Meaning);
        }

        [Theory]
        [InlineData(Key.Escape, KeyModifiers.None, false)]
        [InlineData(Key.Return, KeyModifiers.None, false)]
        [InlineData(Key.C, Ctrl, false)]
        [InlineData(Key.F4, Alt, false)]
        [InlineData(Key.LeftShift, Shift, false)]
        [InlineData(Key.T, Shift, true)]
        [InlineData(Key.Up, KeyModifiers.None, true)]
        [InlineData(Key.K, KeyModifiers.Meta, false)]
        [InlineData(Key.Tab, KeyModifiers.None, false)]
        [InlineData(Key.Tab, Alt, false)]
        [InlineData(Key.Tab, Ctrl | Alt, false)]
        public void SomeKeysCannotBeChosen(Key key, KeyModifiers modifiers, bool isHeld) => Assert.NotNull(KeyMap.IsAllowed(new KeyChord(key, modifiers), isHeld));

        [Theory]
        [InlineData(Key.T, KeyModifiers.None, true)]
        [InlineData(Key.E, Ctrl | Alt, true)]
        [InlineData(Key.F8, KeyModifiers.None, false)]
        [InlineData(Key.K, Ctrl, false)]
        [InlineData(Key.R, Alt, false)]
        public void AKeyThatMayWriteIsKnown(Key key, KeyModifiers modifiers, bool expected) => Assert.Equal(expected, new KeyChord(key, modifiers).MayWrite);
    }
}

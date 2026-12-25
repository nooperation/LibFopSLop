using LibFopSLop.Client;
using LibFopSLop.Client.Animations;
using Xunit;

namespace LibFopSLop.Tests
{
    public class AnimationOverriderTests
    {
        private static readonly Guid Stand = AnimationsClient.StandAnimationId;
        private static readonly Guid Walk = AnimationsClient.WalkAnimationId;
        private static readonly Guid Sit = new("1a5fe8ac-a804-8a5d-7cbd-56bd83184568");
        private static readonly Guid GroundSit = new("1a2bd58e-87ff-0df8-0b4c-53e047b0bb6e");
        private static readonly Guid Hover = new("4ae8016b-31b9-03bb-c401-b1ea941db41d");
        private static readonly Guid Typing = new("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9");
        private static readonly Guid Seat = Guid.NewGuid();
        private static readonly OverriderSurroundings Open = new();

        private static OverrideAnimation Animation(string name) => new(name, Guid.NewGuid(), Guid.NewGuid());

        private static OverrideAnimation[] Fill(AnimationOverrideSet set, OverrideState state, int count, double seconds = 0, bool random = false)
        {
            var animations = Enumerable.Range(0, count).Select(index => Animation($"{state} {index}")).ToArray();
            var target = set.For(state);
            target.Steps.AddRange(animations.Select(static animation => new OverrideStep(animation)));
            target.CycleSeconds = seconds;
            target.Random = random;
            return animations;
        }

        private static AvatarAnimationSignal[] Signals(params Guid[] ids)
        {
            return [.. ids.Select(static (id, index) => new AvatarAnimationSignal(id, index + 1, null))];
        }

        private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void TheReplacementFollowsWhatTheAvatarDoes()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var walk = Fill(set, OverrideState.Walking, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };

            Assert.Equal([(stand, true)], overrider.Update(Signals(Stand), Open, At(0)));
            Assert.Empty(overrider.Update(Signals(Stand, stand), Open, At(1)));
            Assert.Equal([(walk, true), (stand, false)], overrider.Update(Signals(stand, Walk), Open, At(2)));
            Assert.Equal(OverrideState.Walking, overrider.CurrentState);

            // Something the set does not replace
            Assert.Equal([(walk, false)], overrider.Update(Signals(walk, Hover), Open, At(3)));
        }

        [Fact]
        public void TheAnimationThatStartedLastDecides()
        {
            var set = new AnimationOverrideSet();
            var walk = Fill(set, OverrideState.Walking, 1)[0].AssetId;
            Fill(set, OverrideState.Standing, 1);
            var overrider = new AnimationOverrider { Set = set };

            var requests = overrider.Update([new(Walk, 9, null), new(Stand, 4, null)], Open, At(0));

            Assert.Equal([(walk, true)], requests);
        }

        [Fact]
        public void TakingTheSetAwayStopsEverything()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var always = Fill(set, OverrideState.Always, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            Assert.Equal([(stand, true), (always, true)], overrider.Update(Signals(Stand), Open, At(0)));

            overrider.Set = null;

            Assert.Equal(new HashSet<(Guid, bool)> { (stand, false), (always, false) }, overrider.Update(Signals(Stand, stand, always), Open, At(1)).ToHashSet());
            Assert.Empty(overrider.Playing);
        }

        [Fact]
        public void AnEmptySignalKeepsThePose()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));

            Assert.Empty(overrider.Update([], Open, At(1)));
            Assert.Contains(stand, overrider.Playing);
        }

        [Fact]
        public void TheListAdvancesAfterItsTime()
        {
            var set = new AnimationOverrideSet();
            var stands = Fill(set, OverrideState.Standing, 3, seconds: 30);
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));
            var signals = Signals(Stand, stands[0].AssetId);

            Assert.Empty(overrider.Update(signals, Open, At(29)));
            Assert.Equal([(stands[1].AssetId, true), (stands[0].AssetId, false)], overrider.Update(signals, Open, At(30)));
            Assert.Equal([(stands[2].AssetId, true), (stands[1].AssetId, false)], overrider.Update(Signals(Stand, stands[1].AssetId), Open, At(60)));
            Assert.Equal([(stands[0].AssetId, true), (stands[2].AssetId, false)], overrider.Update(Signals(Stand, stands[2].AssetId), Open, At(90)));
        }

        [Fact]
        public void ATimeEditedWhileItPlaysCounts()
        {
            var set = new AnimationOverrideSet();
            var stands = Fill(set, OverrideState.Standing, 2);
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));

            set.For(OverrideState.Standing).CycleSeconds = 100;
            Assert.Empty(overrider.Update(Signals(Stand, stands[0].AssetId), Open, At(10)));
            set.For(OverrideState.Standing).CycleSeconds = 8;
            Assert.Empty(overrider.Update(Signals(Stand, stands[0].AssetId), Open, At(20)));
            Assert.Empty(overrider.Update(Signals(Stand, stands[0].AssetId), Open, At(27)));
            Assert.Contains((stands[1].AssetId, true), overrider.Update(Signals(Stand, stands[0].AssetId), Open, At(28)));

            set.For(OverrideState.Standing).CycleSeconds = 0;
            Assert.Empty(overrider.Update(Signals(Stand, stands[1].AssetId), Open, At(100)));
        }

        [Fact]
        public void WithoutATimeTheSameOneReturns()
        {
            var set = new AnimationOverrideSet();
            var stands = Fill(set, OverrideState.Standing, 3);
            Fill(set, OverrideState.Walking, 1);
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));
            overrider.Update(Signals(Walk), Open, At(1));

            Assert.Contains((stands[0].AssetId, true), overrider.Update(Signals(Stand), Open, At(2)));
        }

        [Fact]
        public void RandomNeverRepeatsAtOnce()
        {
            var set = new AnimationOverrideSet();
            Fill(set, OverrideState.Standing, 4, seconds: 5, random: true);
            var random = new Random(3);
            var overrider = new AnimationOverrider(random.Next) { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));
            var seen = new HashSet<int>();
            for (var turn = 1; turn < 40; turn++)
            {
                var before = overrider.Position(OverrideState.Standing);
                overrider.Update(Signals(Stand), Open, At(turn * 5));
                Assert.NotEqual(before, overrider.Position(OverrideState.Standing));
                seen.Add(overrider.Position(OverrideState.Standing));
            }

            Assert.Equal(4, seen.Count);
        }

        [Fact]
        public void TheUserMovesThroughTheList()
        {
            var set = new AnimationOverrideSet();
            var stands = Fill(set, OverrideState.Standing, 3, seconds: 30);
            var walks = Fill(set, OverrideState.Walking, 3, seconds: 30);
            var overrider = new AnimationOverrider { Set = set };
            Assert.False(overrider.Move(1, At(0)));
            overrider.Update(Signals(Stand), Open, At(0));

            Assert.True(overrider.Move(-1, At(10)));
            Assert.Contains((stands[2].AssetId, true), overrider.Update(Signals(Stand), Open, At(10)));
            // The time starts again
            Assert.Empty(overrider.Update(Signals(Stand, stands[2].AssetId), Open, At(35)));
            Assert.NotEmpty(overrider.Update(Signals(Stand, stands[2].AssetId), Open, At(40)));

            // Picked before it is needed
            Assert.True(overrider.MoveTo(OverrideState.Walking, 1, At(41)));
            Assert.Contains((walks[1].AssetId, true), overrider.Update(Signals(Walk), Open, At(42)));
        }

        [Fact]
        public void AShorterListKeepsPlaying()
        {
            var set = new AnimationOverrideSet();
            var stands = Fill(set, OverrideState.Standing, 3);
            var overrider = new AnimationOverrider { Set = set };
            overrider.MoveTo(OverrideState.Standing, 2, At(0));
            overrider.Update(Signals(Stand), Open, At(0));

            set.For(OverrideState.Standing).Steps.RemoveAt(2);
            Assert.Equal([(stands[1].AssetId, true), (stands[2].AssetId, false)], overrider.Update(Signals(Stand), Open, At(1)));

            set.For(OverrideState.Standing).Steps.Clear();
            Assert.Equal([(stands[1].AssetId, false)], overrider.Update(Signals(Stand), Open, At(2)));
        }

        [Fact]
        public void ASitIsReplacedOnlyWhenAskedAndTheSeatIsQuiet()
        {
            var set = new AnimationOverrideSet();
            var sit = Fill(set, OverrideState.Sitting, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            var seated = new OverriderSurroundings(SitsOnObject: true) { IsPartOfSeat = id => id == Seat };
            AvatarAnimationSignal[] quiet = [new(Sit, 1, null), new(Guid.NewGuid(), 2, Guid.NewGuid())];
            AvatarAnimationSignal[] animated = [new(Sit, 1, null), new(Guid.NewGuid(), 2, Seat)];

            Assert.Empty(overrider.Update(quiet, seated, At(0)));
            set.ReplaceSits = true;
            Assert.Equal([(sit, true)], overrider.Update(quiet, seated, At(1)));
            Assert.Equal([(sit, false)], overrider.Update(animated, seated, At(2)));
            set.YieldToSeat = false;
            Assert.Equal([(sit, true)], overrider.Update(animated, seated, At(3)));
        }

        [Fact]
        public void AGroundSitUsedBySeatsIsLeftAlone()
        {
            var set = new AnimationOverrideSet();
            var sit = Fill(set, OverrideState.SittingOnGround, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };

            Assert.Empty(overrider.Update(Signals(GroundSit), new OverriderSurroundings(SitsOnObject: true), At(0)));
            Assert.Equal([(sit, true)], overrider.Update(Signals(GroundSit), Open, At(1)));
        }

        [Fact]
        public void MouselookCanStopStands()
        {
            var set = new AnimationOverrideSet { NoStandsInMouselook = true };
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));

            Assert.Equal([(stand, false)], overrider.Update(Signals(Stand, stand), new OverriderSurroundings(IsMouselook: true), At(1)));
        }

        [Fact]
        public void UnderWaterFlyingBecomesSwimming()
        {
            var set = new AnimationOverrideSet();
            var hover = Fill(set, OverrideState.Hovering, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            var water = new OverriderSurroundings(IsUnderWater: true);

            // Without swimming animations the flying ones stay
            Assert.Equal([(hover, true)], overrider.Update(Signals(Hover), water, At(0)));
            var floating = Fill(set, OverrideState.Floating, 1)[0].AssetId;
            Assert.Equal([(floating, true), (hover, false)], overrider.Update(Signals(Hover, hover), water, At(1)));
            Assert.Equal([(hover, true), (floating, false)], overrider.Update(Signals(Hover, floating), Open, At(2)));
        }

        [Fact]
        public void TypingPlaysNextToTheStand()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var typing = Fill(set, OverrideState.Typing, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));

            Assert.Equal([(typing, true)], overrider.Update(Signals(Stand, stand, Typing), Open, At(1)));
            Assert.Equal([(typing, false)], overrider.Update(Signals(Stand, stand, typing), Open, At(2)));
        }

        [Fact]
        public void ABuiltInReplacementDoesNotMisleadTheOverrider()
        {
            var set = new AnimationOverrideSet();
            set.For(OverrideState.Standing).Steps.Add(new OverrideStep(new OverrideAnimation("hover", Hover)));
            var walk = Fill(set, OverrideState.Walking, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };

            Assert.Equal([(Hover, true)], overrider.Update(Signals(Stand), Open, At(0)));
            Assert.Empty(overrider.Update(Signals(Stand, Hover), Open, At(1)));
            Assert.Equal(OverrideState.Standing, overrider.CurrentState);
            Assert.Equal([(walk, true), (Hover, false)], overrider.Update(Signals(Walk, Hover), Open, At(2)));
        }

        [Fact]
        public void ALostRequestIsRepeatedAFewTimes()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            var sent = 0;
            for (var second = 0; second < 120; second++)
            {
                sent += overrider.Update(Signals(Stand), Open, At(second)).Count;
            }

            Assert.Equal(4, sent);

            // Once seen, a later loss is repeated again
            overrider.Update(Signals(Stand, stand), Open, At(121));
            Assert.Equal([(stand, true)], overrider.Update(Signals(Stand), Open, At(130)));
        }

        [Fact]
        public void AnAnimationThatRanOutIsNotStartedAgainUntilItsTurnComes()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var walk = Fill(set, OverrideState.Walking, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));
            overrider.Update(Signals(Stand, stand), Open, At(1));

            overrider.Ended(stand);

            Assert.Empty(overrider.Update(Signals(Stand), Open, At(60)));
            Assert.Equal([(walk, true), (stand, false)], overrider.Update(Signals(Walk), Open, At(61)));
            Assert.Equal([(stand, true), (walk, false)], overrider.Update(Signals(Stand, walk), Open, At(62)));
        }

        [Fact]
        public void ForgettingSendsNothingAndStartsAfresh()
        {
            var set = new AnimationOverrideSet();
            var stand = Fill(set, OverrideState.Standing, 1)[0].AssetId;
            var overrider = new AnimationOverrider { Set = set };
            overrider.Update(Signals(Stand), Open, At(0));

            overrider.Forget();

            Assert.Empty(overrider.Playing);
            Assert.Equal([(stand, true)], overrider.Update(Signals(Stand), Open, At(1)));
        }

        [Fact]
        public void ANotecardBecomesASet()
        {
            var items = new[] { "walk 1", "walk 2", "stand, relaxed", "arms", "legs" }.ToDictionary(static name => name, Animation);
            const string text = "# a remark\r\n[ Walking ]walk 1|walk 2\r\n\r\n[ Standing ]stand, relaxed|arms, legs|missing\n[ Sitting On Ground ]\n[ Dancing ]walk 1\nnonsense\n[Stand.2]walk 2";

            var result = AnimationOverrideImport.ReadNotecard("Mine", text, items.GetValueOrDefault);

            Assert.Equal("Mine", result.Set.Name);
            Assert.Equal(["walk 1", "walk 2"], result.Set.For(OverrideState.Walking).Steps.Select(static step => step.Name));
            Assert.Equal(["stand, relaxed", "arms, legs", "walk 2"], result.Set.For(OverrideState.Standing).Steps.Select(static step => step.Name));
            Assert.Equal(2, result.Set.For(OverrideState.Standing).Steps[1].Animations.Count);
            Assert.False(result.Set.Has(OverrideState.SittingOnGround));
            Assert.Equal(
                ["The animation \"missing\" was not found.", "Line 6: there is no state called \"Dancing\".", "Line 7 does not start with a state in brackets."],
                result.Problems);
        }

        [Fact]
        public void FolderNamesCarryTheOptions()
        {
            var set = AnimationOverrideImport.ReadSetFolderName("My set:SO:DM");
            Assert.Equal(("My set", true, false, true), (set.Name, set.ReplaceSits, set.YieldToSeat, set.NoStandsInMouselook));
            Assert.Equal((OverrideState.Standing, 30.5, true), AnimationOverrideImport.ReadStateFolderName("Standing:CT30.50:CY:RN"));
            Assert.Equal((OverrideState.Walking, 0.0, false), AnimationOverrideImport.ReadStateFolderName("Walking:CT30:RN"));
            Assert.Null(AnimationOverrideImport.ReadStateFolderName("Notes"));
            Assert.Equal((3, false), AnimationOverrideImport.ReadGroupFolderName("Group 1:OR3"));
            Assert.Equal((null, true), AnimationOverrideImport.ReadGroupFolderName("Hands:TR:CT5.00:CY"));
        }

        [Fact]
        public void EveryStateHasItsOwnName()
        {
            Assert.Equal(Enum.GetValues<OverrideState>(), OverrideStates.All);
            Assert.All(OverrideStates.All, static state => Assert.Equal(state, OverrideStates.Parse(OverrideStates.Label(state))));
        }
    }
}

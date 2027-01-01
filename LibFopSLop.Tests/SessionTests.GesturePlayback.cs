using System.Diagnostics;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        private static ActiveGesture CreateGesture(params GestureStep[] steps)
        {
            return new ActiveGesture(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "Test gesture",
                "testtrigger",
                "replaced",
                0xA2,
                0,
                steps);
        }

        [Fact]
        public void GestureAutocompleteRowsFollowTheOfficialFilter()
        {
            var active = new[]
            {
                CreateGesture() with { Name = "Wave", Trigger = "/wave" },
                CreateGesture() with { Name = "Wave again", Trigger = "/wave" },
                CreateGesture() with { Name = "Wink", Trigger = "/Wink" },
                CreateGesture() with { Name = "Plain", Trigger = "wow" },
                CreateGesture() with { Name = "Bow", Trigger = "/bow" },
                CreateGesture() with { Name = "Silent", Trigger = string.Empty },
            };
            var rows = new List<GestureAutocompleteRow>();

            Assert.True(GestureClient.BuildAutocompleteRows(active, "/W", rows, out var total));
            Assert.Equal(2, total);
            Assert.Equal([new GestureAutocompleteRow("/Wink", "Wink"), new GestureAutocompleteRow("/wave", "Wave")], rows);

            // A bare slash, a space in the line, a line without the slash or no match all close the list.
            Assert.False(GestureClient.BuildAutocompleteRows(active, "/", rows, out _));
            Assert.False(GestureClient.BuildAutocompleteRows(active, "/wave hi", rows, out _));
            Assert.False(GestureClient.BuildAutocompleteRows(active, "wo", rows, out _));
            Assert.False(GestureClient.BuildAutocompleteRows(active, "/x", rows, out total));
            Assert.Empty(rows);
            Assert.Equal(0, total);

            var many = Enumerable.Range(0, 60).Select(i => CreateGesture() with { Name = $"G{i}", Trigger = $"/g{i:D2}" }).ToArray();
            Assert.True(GestureClient.BuildAutocompleteRows(many, "/g", rows, out total));
            Assert.Equal(60, total);
            Assert.Equal(GestureClient.MaxAutocompleteRows, rows.Count);
            Assert.Equal("/g49", rows[^1].Trigger);
        }

        [Fact]
        public void GestureTriggerRevisionMatchesTheOfficialTokenizer()
        {
            var wave = CreateGesture(new GestureChatStep("waves at")) with { Trigger = "wave", ReplaceText = "waves at" };
            var bow = CreateGesture(new GestureChatStep("bows")) with { Trigger = "bow", ReplaceText = string.Empty };
            var active = new[] { wave, bow };

            var replaced = GestureClient.MatchTrigger(active, "hi wave now");
            Assert.True(replaced.Found);
            Assert.Same(wave, replaced.Gesture);
            Assert.Equal("hi waves at now", replaced.Text);

            // The official preserves the user's capitalization only when the replacement differs just by
            // case (LLStringUtil::compareInsensitive(cur_token, replace_text)).
            var shout = CreateGesture(new GestureChatStep("SHOUT")) with { Trigger = "shout", ReplaceText = "SHOUT" };
            Assert.Equal("Shout", GestureClient.MatchTrigger(new[] { shout }, "Shout").Text);
            Assert.Equal("shout", GestureClient.MatchTrigger(new[] { shout }, "shout").Text);

            // An empty replace text removes the matched token entirely (llgesturemgr.cpp:673-693).
            var dropped = GestureClient.MatchTrigger(active, "bow now");
            Assert.True(dropped.Found);
            Assert.Same(bow, dropped.Gesture);
            Assert.Equal("now", dropped.Text);

            // Only the first matching token triggers; later tokens pass through unchanged.
            var firstOnly = GestureClient.MatchTrigger(active, "wave wave");
            Assert.True(firstOnly.Found);
            Assert.Equal("waves at wave", firstOnly.Text);

            var caseInsensitive = GestureClient.MatchTrigger(active, "WAVE please");
            Assert.True(caseInsensitive.Found);
            Assert.Equal("waves at please", caseInsensitive.Text);

            // Multiple spaces collapse because the official reassembles space-delimited tokens.
            Assert.Equal("a waves at b", GestureClient.MatchTrigger(active, "a  wave   b").Text);

            var none = GestureClient.MatchTrigger(active, "nothing here");
            Assert.False(none.Found);
            Assert.Equal("nothing here", none.Text);
            Assert.Null(none.Gesture);
        }

        [Fact]
        public void GestureKeyMatchHonoursTheKeyMaskAndWaitingRelease()
        {
            var gesture = CreateGesture(new GestureChatStep("hello")) with { Key = 0xA5, Mask = 0 };
            var active = new[] { gesture };
            Assert.Same(gesture, GestureClient.MatchKey(active, 0xA5, 0));
            Assert.Null(GestureClient.MatchKey(active, 0xA5, 0x4));
            Assert.Null(GestureClient.MatchKey(active, 0, 0));
            Assert.Null(GestureClient.MatchKey(active, 0xA5, 0, _ => true));

            var other = CreateGesture(new GestureChatStep("other")) with { Key = 0xA5, Mask = 0 };
            var shared = new[] { gesture, other };
            var matched = GestureClient.MatchKey(shared, 0xA5, 0, candidate => ReferenceEquals(candidate, gesture));
            Assert.Same(other, matched);
        }

        [Fact]
        public void GesturesWithoutAKeyNeverMatch()
        {
            // KEY_NONE is 0xFF in gesture assets (indra_constants.h:153).
            var keyless = CreateGesture(new GestureChatStep("hello")) with { Key = GestureClient.NoKey, Mask = 0 };
            Assert.Null(GestureClient.MatchKey(new[] { keyless }, GestureClient.NoKey, 0));
            Assert.Null(GestureClient.MatchKey(new[] { keyless }, 0xA5, 0));
        }

        [Fact]
        public async Task GesturePlaybackSendsAnimationsSoundChatAndWaits()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // Drain any region-entry animation the client sends before the gesture.
                await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(150), token);

                var animation = Guid.NewGuid();
                var sound = Guid.NewGuid();
                var gesture = CreateGesture(
                    new GestureAnimationStep("wave", animation),
                    new GestureChatStep("hello"),
                    new GestureSoundStep("click", sound),
                    new GestureWaitStep(0.1f, 1),
                    new GestureAnimationStep("wave", animation, 1),
                    new GestureChatStep("done"));

                var started = Stopwatch.StartNew();
                var playback = client.Gestures.PlayAsync(gesture, cancellationToken: token);
                await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                await grid.Simulator.ExpectAsync(MessageId.SoundTrigger, token);
                await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                var waitElapsed = started.Elapsed;

                // The animation-stop and second chat follow the 100 ms wait step.
                await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                await playback.WaitAsync(TimeSpan.FromSeconds(5), token);
                Assert.True(waitElapsed >= TimeSpan.FromMilliseconds(40), $"The wait step only delayed {waitElapsed.TotalMilliseconds:0} ms.");
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task GestureChatForAnObjectGoesToItsChannel()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                // A channel without words is nothing to say, and does not end the gesture
                var gesture = CreateGesture(new GestureChatStep("/5 Hi"), new GestureChatStep("/7"), new GestureChatStep("//Hi"), new GestureChatStep("Hi"));
                var playback = client.Gestures.PlayAsync(gesture, cancellationToken: token);
                foreach (var expected in new[] { "03004869000105000000", "03004869000107000000", "03004869000100000000" })
                {
                    var sent = await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                    Assert.Equal(expected, Convert.ToHexString(sent.Body[32..]));
                }

                await playback.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task StoppingAGestureEndsItsStepsAndItsAnimations()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                await grid.Simulator.TryExpectAsync(MessageId.AgentAnimation, TimeSpan.FromMilliseconds(150), token);
                using var events = client.Subscribe<GestureFinishedEvent>();
                await using var reader = events.ReadAllAsync(token).GetAsyncEnumerator(token);
                var animation = Guid.NewGuid();
                var gesture = CreateGesture(new GestureAnimationStep("dance", animation));
                Assert.False(client.Gestures.Stop(gesture.ItemId));

                // The steps are done at once, but the gesture plays until its animation ends (mWaitingAtEnd).
                var playback = client.Gestures.PlayAsync(gesture, cancellationToken: token);
                var start = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(animation, new Guid(start.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(1, start.Body[49]);
                await Task.Delay(100, token);
                Assert.False(playback.IsCompleted);
                Assert.True(client.Gestures.IsPlaying(gesture.ItemId));

                Assert.True(client.Gestures.Stop(gesture.ItemId));
                var stop = await grid.Simulator.ExpectAsync(MessageId.AgentAnimation, token);
                Assert.Equal(animation, new Guid(stop.Body.AsSpan(33, 16), bigEndian: true));
                Assert.Equal(0, stop.Body[49]);
                await playback.WaitAsync(TimeSpan.FromSeconds(5), token);
                Assert.False(client.Gestures.IsPlaying(gesture.ItemId));
                Assert.Null((await ExpectEventAsync<GestureFinishedEvent>(reader, _ => true)).ErrorCode);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public void EveryBuiltInGestureAnimationHasAnId()
        {
            var offered = LibFopSLop.Client.Animations.BuiltInAnimations.ForGestures;
            Assert.Equal(69, offered.Count);
            Assert.Equal(69, offered.Select(entry => entry.Id).Distinct().Count());
            Assert.Contains(offered, entry => entry.Label == "Wave");
        }

        [Fact]
        public async Task KeyTriggeredGestureWaitsForTheKeyRelease()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var gesture = CreateGesture(
                    new GestureWaitStep(0f, 4),
                    new GestureChatStep("after"));
                var playback = client.Gestures.PlayAsync(gesture, fromKeyPress: true, token);

                // WAIT_FLAG_KEY_RELEASE holds the chat step until the matching key is released.
                Assert.Null(await grid.Simulator.TryExpectAsync(MessageId.ChatFromViewer, TimeSpan.FromMilliseconds(200), token));
                client.Gestures.NotifyKeyReleased(gesture.Key, gesture.Mask);
                await grid.Simulator.ExpectAsync(MessageId.ChatFromViewer, token);
                await playback.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}

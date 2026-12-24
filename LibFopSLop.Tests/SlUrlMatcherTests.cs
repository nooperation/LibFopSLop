using LibFopSLop.Client;

namespace LibFopSLop.Tests
{
    public sealed class SlUrlMatcherTests
    {
        private const string AgentId = "0e346d8b-4433-4d66-a6b0-fd37083abc4c";

        // The official entry tests, llui/tests/llurlentry_test.cpp (testRegex): each entry alone, the link it returns.
        [Theory]
        [InlineData(SlUrlKind.Http, "htp://slurl.com/", "")]
        [InlineData(SlUrlKind.Http, "http://slurl.com/", "http://slurl.com/")]
        [InlineData(SlUrlKind.Http, "http://slurl.com", "http://slurl.com")]
        [InlineData(SlUrlKind.Http, "http://slurl.com/about.php", "http://slurl.com/about.php")]
        [InlineData(SlUrlKind.Http, "https://slurl.com/about.php", "https://slurl.com/about.php")]
        [InlineData(SlUrlKind.Http, "XX http://slurl.com/ XX", "http://slurl.com/")]
        [InlineData(SlUrlKind.Http, "XX http://slurl.com/about.php http://secondlife.com/ XX", "http://slurl.com/about.php")]
        [InlineData(SlUrlKind.Http, "XX http://nobody@slurl.com:80/about.php http://secondlife.com/ XX", "http://nobody@slurl.com:80/about.php")]
        [InlineData(SlUrlKind.Http, "XX http://nobody@slurl.com:80/about.php?title=hi%20there http://secondlife.com/ XX", "http://nobody@slurl.com:80/about.php?title=hi%20there")]
        [InlineData(SlUrlKind.Http, "XX http://slurl.com/?title=Hi,There, XX", "http://slurl.com/?title=Hi,There,")]
        [InlineData(SlUrlKind.Http, "XX http://slurl.com/index.php. XX", "http://slurl.com/index.php.")]
        [InlineData(SlUrlKind.Http, "XX http://en.wikipedia.org/wiki/JIRA_(software) XX", "http://en.wikipedia.org/wiki/JIRA_(software)")]
        [InlineData(SlUrlKind.Http, "XX http://jira.secondlife.com/secure/attachment/17990/eggy+avs+in+1.21.0+(93713)+public+nightly.jpg XX", "http://jira.secondlife.com/secure/attachment/17990/eggy+avs+in+1.21.0+(93713)+public+nightly.jpg")]
        [InlineData(SlUrlKind.Http, "XX\nhttp://www.secondlife.com/\nXX", "http://www.secondlife.com/")]
        [InlineData(SlUrlKind.Http, "http://test", "")]
        [InlineData(SlUrlKind.Http, "http://test .com", "")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.example.org]", "")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.example.org", "")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.example.org Label", "")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.example.org  Text]", "http://www.example.org")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.example.org\t Text]", "http://www.example.org")]
        [InlineData(SlUrlKind.HttpLabel, "XXX [https://www.secondlife.com/ Second Life] YYY", "https://www.secondlife.com/")]
        [InlineData(SlUrlKind.HttpLabel, "[http://www.secondlife.com/?test=Hi%20There Second Life]", "http://www.secondlife.com/?test=Hi%20There")]
        [InlineData(SlUrlKind.Slurl, "htp://slurl.com/secondlife/Ahern/50/50/50/", "")]
        [InlineData(SlUrlKind.Slurl, "http://slurl.com/secondlife/", "")]
        [InlineData(SlUrlKind.Slurl, "hhtp://slurl.com/secondlife/Ahern/50/FOO/50/", "")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/50/50/50/ XXX", "http://slurl.com/secondlife/Ahern/50/50/50/")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/50/50/50 XXX", "http://slurl.com/secondlife/Ahern/50/50/50")]
        [InlineData(SlUrlKind.Slurl, "XXX http://SLUrl.com/SecondLife/Ahern/50/50/50/ XXX", "http://SLUrl.com/SecondLife/Ahern/50/50/50/")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/50/50 XXX", "http://slurl.com/secondlife/Ahern/50/50")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/50 XXX", "http://slurl.com/secondlife/Ahern/50")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/ XXX", "http://slurl.com/secondlife/Ahern/")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Ahern/50/50/50/?title=YOUR%20TITLE%20HERE! XXX", "http://slurl.com/secondlife/Ahern/50/50/50/?title=YOUR%20TITLE%20HERE!")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/Burning%20Life%20(Hyper)/27/210/30 XXX", "http://slurl.com/secondlife/Burning%20Life%20(Hyper)/27/210/30")]
        [InlineData(SlUrlKind.Slurl, "XXX http://slurl.com/secondlife/A'ksha%20Oasis/41/166/701 XXX", "http://slurl.com/secondlife/A%27ksha%20Oasis/41/166/701")]
        [InlineData(SlUrlKind.Agent, "secondlife:///app/agent/0e346d8b-4433-4d66-XXXX-fd37083abc4c/about", "")]
        [InlineData(SlUrlKind.Agent, "XXX secondlife:///app/agent/" + AgentId + "/about XXX", "secondlife:///app/agent/" + AgentId + "/about")]
        [InlineData(SlUrlKind.Agent, "XXX secondlife:///App/AGENT/0E346D8B-4433-4d66-a6b0-fd37083abc4c/About XXX", "secondlife:///App/AGENT/0E346D8B-4433-4d66-a6b0-fd37083abc4c/About")]
        [InlineData(SlUrlKind.Agent, "M x-grid-location-info://lincoln.lindenlab.com/app/AGENT/" + AgentId + "/about M", "x-grid-location-info://lincoln.lindenlab.com/app/AGENT/" + AgentId + "/about")]
        [InlineData(SlUrlKind.Group, "secondlife:///app/group/00005ff3-4044-c79f-XXXX-fb28ae0df991/about", "")]
        [InlineData(SlUrlKind.Group, "XXX secondlife:///app/group/00005ff3-4044-c79f-9de8-fb28ae0df991/inspect XXX", "secondlife:///app/group/00005ff3-4044-c79f-9de8-fb28ae0df991/inspect")]
        [InlineData(SlUrlKind.Place, "secondlife://Ahern/FOO/50/", "")]
        [InlineData(SlUrlKind.Place, "XXX secondlife://Ahern/50/50/50/ XXX", "secondlife://Ahern/50/50/50/")]
        [InlineData(SlUrlKind.Place, "XXX SecondLife://Ahern/50/50/50/ XXX", "SecondLife://Ahern/50/50/50/")]
        [InlineData(SlUrlKind.Place, "XXX secondlife://Ahern/50/50 XXX", "secondlife://Ahern/50/50")]
        [InlineData(SlUrlKind.Place, "XXX secondlife://Burning%20Life%20(Hyper)/27/210/30 XXX", "secondlife://Burning%20Life%20(Hyper)/27/210/30")]
        [InlineData(SlUrlKind.Place, "XXX secondlife://A'ksha%20Oasis/41/166/701 XXX", "secondlife://A%27ksha%20Oasis/41/166/701")]
        [InlineData(SlUrlKind.Place, "XXX x-grid-location-info://lincoln.lindenlab.com/region/All%20Hands/50/50/50 XXX", "x-grid-location-info://lincoln.lindenlab.com/region/All%20Hands/50/50/50")]
        [InlineData(SlUrlKind.Parcel, "secondlife:///app/parcel/0000060e-4b39-e00b-XXXX-d98b1934e3a8/about", "")]
        [InlineData(SlUrlKind.Parcel, "XXX secondlife:///APP/Parcel/0000060e-4b39-e00b-d0c3-d98b1934e3a8/About XXX", "secondlife:///APP/Parcel/0000060e-4b39-e00b-d0c3-d98b1934e3a8/About")]
        [InlineData(SlUrlKind.Teleport, "http://slurl.com/secondlife/Ahern/50/50/50/", "")]
        [InlineData(SlUrlKind.Teleport, "secondlife:///app/teleport/", "")]
        [InlineData(SlUrlKind.Teleport, "second-life:///app/teleport/Ahern/50/50/50/", "")]
        [InlineData(SlUrlKind.Teleport, "XXX secondlife:///app/teleport/Ahern/50/50/50/ XXX", "secondlife:///app/teleport/Ahern/50/50/50/")]
        [InlineData(SlUrlKind.Teleport, "XXX secondlife:///app/teleport/Ahern/ XXX", "secondlife:///app/teleport/Ahern/")]
        [InlineData(SlUrlKind.Teleport, "XXX secondlife:///app/teleport/Ahern/50/50/50/?msg=Your%20text%20here. XXX", "secondlife:///app/teleport/Ahern/50/50/50/?msg=Your%20text%20here.")]
        [InlineData(SlUrlKind.Teleport, "XXX secondlife:///app/teleport/A'ksha%20Oasis/41/166/701 XXX", "secondlife:///app/teleport/A%27ksha%20Oasis/41/166/701")]
        [InlineData(SlUrlKind.Teleport, "XXX x-grid-location-info://lincoln.lindenlab.com/app/teleport/All%20Hands/50/50/50 XXX", "x-grid-location-info://lincoln.lindenlab.com/app/teleport/All%20Hands/50/50/50")]
        [InlineData(SlUrlKind.SlApp, "http:///app/", "")]
        [InlineData(SlUrlKind.SlApp, "secondlife:///app/", "secondlife:///app/")]
        [InlineData(SlUrlKind.SlApp, "secondlife:///APP/foo?title=Hi%20There", "secondlife:///APP/foo?title=Hi%20There")]
        [InlineData(SlUrlKind.SlApp, "secondlife://host/app/", "secondlife://host/app/")]
        [InlineData(SlUrlKind.SlApp, "secondlife://host:8080/foo/bar", "secondlife://host:8080/foo/bar")]
        [InlineData(SlUrlKind.SlAppLabel, "[secondlife:///app/]", "")]
        [InlineData(SlUrlKind.SlAppLabel, "[secondlife:///app/ Label", "")]
        [InlineData(SlUrlKind.SlAppLabel, "[secondlife:///app/agent/" + AgentId + "/about\t Text]", "secondlife:///app/agent/" + AgentId + "/about")]
        [InlineData(SlUrlKind.SlAppLabel, "XXX [secondlife:///app/teleport/Ahern/50/50/50/ Teleport to Ahern] YYY", "secondlife:///app/teleport/Ahern/50/50/50/")]
        [InlineData(SlUrlKind.NoLink, "<nolink>google.com</nolink>", "google.com")]
        [InlineData(SlUrlKind.NoLink, "<nolink>google.com", "")]
        [InlineData(SlUrlKind.NoLink, "<nolink>My Object</nolink>", "My Object")]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/", "")]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/Korea2/a/b/c", "secondlife:///app/region/Korea2/")]
        [InlineData(SlUrlKind.Region, "XXX secondlife:///app/region/Burning%20Life%20(Hyper)/27/210/30 XXX", "secondlife:///app/region/Burning%20Life%20(Hyper)/27/210/30")]
        [InlineData(SlUrlKind.Email, "test@lindenlab.com", "mailto:test@lindenlab.com")]
        [InlineData(SlUrlKind.Email, "mailto:test@lindenlab.com", "mailto:test@lindenlab.com")]
        [InlineData(SlUrlKind.Email, "test@foo.org.us", "mailto:test@foo.org.us")]
        [InlineData(SlUrlKind.Email, "test @foo.com", "")]
        [InlineData(SlUrlKind.Email, "test@ foo.com", "")]
        [InlineData(SlUrlKind.SecondlifeUrl, "this url should match http://lindenlab.com/products/second-life", "http://lindenlab.com/products/second-life")]
        [InlineData(SlUrlKind.SecondlifeUrl, "let's specify some port https://secondlife.com:888/status", "https://secondlife.com:888/status")]
        [InlineData(SlUrlKind.SecondlifeUrl, "let's specify some port for HTTP http://secondlife.com:888/status", "")]
        [InlineData(SlUrlKind.SecondlifeUrl, "looks like an url something www.marketplace.secondlife.com/products but no https prefix", "")]
        [InlineData(SlUrlKind.SecondlifeUrl, "so let's add a protocol https://www.marketplace.secondlife.com:8888/products", "https://www.marketplace.secondlife.com:8888/products")]
        [InlineData(SlUrlKind.SimpleSecondlifeUrl, "this url should match http://lindenlab.com", "http://lindenlab.com")]
        [InlineData(SlUrlKind.SimpleSecondlifeUrl, "search something https://marketplace.secondlife.com on marketplace", "https://marketplace.secondlife.com")]
        [InlineData(SlUrlKind.SimpleSecondlifeUrl, "and even no www something lindenlab.com", "")]
        [InlineData(SlUrlKind.IPv6, "this url should match http://[::1]/file.mp3", "http://[::1]/file.mp3")]
        [InlineData(SlUrlKind.IPv6, "let's specify some port http://[2001:0db8:11a3:09d7:1f34:8a2e:07a0:765d]:8080", "http://[2001:0db8:11a3:09d7:1f34:8a2e:07a0:765d]:8080")]
        [InlineData(SlUrlKind.IPv6, "looks like an url something [2001:0db8:11a3:09d7:1f34:8a2e:07a0:765d] but no https prefix", "")]
        [InlineData(SlUrlKind.IPv6, "http://[ 2001:0db8:11a3:09d7:1f34:8a2e:07a0:765d ]", "")]
        public void SingleEntryMatchesAsTheOfficialEntryTests(SlUrlKind kind, string text, string expectedUrl)
        {
            var match = SlUrlMatcher.MatchSingleEntry(kind, text);
            Assert.Equal(expectedUrl, match?.Url ?? string.Empty);
        }

        // testLabel and testLocation in the official entry tests (LLUrlEntryRegion), plus the other location labels.
        [Theory]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/Ahern/50/50/50/", "Ahern (50,50,50)", "Ahern")]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/Ahern/50/50", "Ahern (50,50)", "Ahern")]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/Ahern/50/", "Ahern (50)", "Ahern")]
        [InlineData(SlUrlKind.Region, "XXX secondlife:///app/region/Ahern XXX", "Ahern", "Ahern")]
        [InlineData(SlUrlKind.Region, "secondlife:///app/region/Product%20Engine", "Product Engine", "Product Engine")]
        [InlineData(SlUrlKind.Slurl, "http://maps.secondlife.com/secondlife/Ahern/8/10/41", "Ahern (8,10,41)", "Ahern/8/10/41")]
        [InlineData(SlUrlKind.Place, "secondlife://Dore/128/128/30", "Dore (128,128,30)", "Dore/128/128/30")]
        [InlineData(SlUrlKind.Teleport, "secondlife:///app/teleport/Sandbox%20Island/170/150/26", "Teleport to Sandbox Island (170,150,26)", "Sandbox%20Island/170/150/26")]
        [InlineData(SlUrlKind.WorldMap, "secondlife:///app/worldmap/Ahern", "Show Map for Ahern (128,128,0)", "Ahern")]
        public void LocationLinksAreLabelledAsTheOfficialViewer(SlUrlKind kind, string text, string label, string location)
        {
            var match = SlUrlMatcher.MatchSingleEntry(kind, text);
            Assert.NotNull(match);
            Assert.Equal(label, match.Label);
            Assert.Equal(location, match.Location);
        }

        [Fact]
        public void RegistryPrefersTheEarliestLinkAndTheFirstRegisteredEntry()
        {
            var text = "see secondlife:///app/agent/" + AgentId + "/about and http://example.com/a.";
            var matches = SlUrlMatcher.FindAll(text);
            Assert.Equal(2, matches.Count);
            Assert.Equal(SlUrlKind.Agent, matches[0].Kind);
            Assert.Equal(text.IndexOf("secondlife:", StringComparison.Ordinal), matches[0].Start);
            Assert.Equal(new Guid(AgentId), matches[0].Id);
            Assert.Equal(SlUrlUnderline.OnHover, matches[0].Underline);

            // The trailing period ends the link without being part of it (matchRegex).
            Assert.Equal(SlUrlKind.Http, matches[1].Kind);
            Assert.Equal("http://example.com/a", text.Substring(matches[1].Start, matches[1].Length));
            Assert.Equal("http://example.com", matches[1].Label);
            Assert.Equal("/a", matches[1].Query);
        }

        [Fact]
        public void MapsAddressIsALocationLinkAndAnOutOfRangeOneIsNot()
        {
            var good = Assert.Single(SlUrlMatcher.FindAll("go to https://maps.secondlife.com/secondlife/Ahern/8/10/41 now"));
            Assert.Equal(SlUrlKind.Slurl, good.Kind);
            Assert.Equal("Ahern (8,10,41)", good.Label);

            var bad = Assert.Single(SlUrlMatcher.FindAll("go to https://maps.secondlife.com/secondlife/Ahern/300/10/41 now"));
            Assert.Equal(SlUrlKind.InvalidSlurl, bad.Kind);
        }

        [Fact]
        public void NameLinksAndMentionsNeedANameAndNoLinkTextIsPlain()
        {
            var id = new Guid(AgentId);
            var names = new Names();
            var matches = SlUrlMatcher.FindAll(
                "hmm secondlife:///app/agent/" + AgentId + "/completename wow <nolink>secondlife:///app/agent/" + AgentId + "/about</nolink> hi secondlife:///app/agent/" + AgentId + "/mention");
            Assert.Equal(3, matches.Count);
            Assert.Equal(SlUrlKind.AgentCompleteName, matches[0].Kind);
            Assert.False(matches[0].IsLink);
            Assert.Equal(SlUrlMatcher.LoadingLabel, SlUrlMatcher.ResolveLabel(matches[0], null));
            Assert.Equal("Cerise (cerise.sorbet)", SlUrlMatcher.ResolveLabel(matches[0], names));

            Assert.Equal(SlUrlKind.NoLink, matches[1].Kind);
            Assert.False(matches[1].IsLink);
            Assert.Equal("secondlife:///app/agent/" + AgentId + "/about", matches[1].Label);

            Assert.True(matches[2].IsMention);
            Assert.Equal(SlUrlUnderline.Never, matches[2].Underline);
            Assert.Equal("@Cerise Sorbet", SlUrlMatcher.ResolveLabel(matches[2], names));
            Assert.True(SlUrlMatcher.ContainsAgentMention("hi secondlife:///app/agent/" + AgentId + "/mention", id));
            Assert.False(SlUrlMatcher.ContainsAgentMention("hi secondlife:///app/agent/" + AgentId + "/about", id));
        }

        [Theory]
        [InlineData("/im", "IM Cerise Sorbet", "Click to IM this Resident")]
        [InlineData("/pay", "Pay Cerise Sorbet", "Click to Pay this Resident")]
        [InlineData("/offerteleport", "Offer Teleport to Cerise Sorbet", "Click to offer a teleport request to this Resident")]
        [InlineData("/requestfriend", "Friend Request Cerise Sorbet", "Click to send a friend request to this Resident")]
        [InlineData("/about", "Cerise Sorbet", "Click to view this Resident's profile")]
        public void AgentVerbsPrefixTheName(string verb, string label, string tooltip)
        {
            var match = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/agent/" + AgentId + verb));
            Assert.Equal(label, SlUrlMatcher.ResolveLabel(match, new Names()));
            Assert.Equal(tooltip, match.Tooltip);
        }

        [Fact]
        public void WikiLinkShowsItsLabelUnlessTheLabelIsAnotherAddress()
        {
            var labelled = Assert.Single(SlUrlMatcher.FindAll("[http://www.example.org Example site]"));
            Assert.Equal(SlUrlKind.HttpLabel, labelled.Kind);
            Assert.Equal("Example site", labelled.Label);
            Assert.Equal("http://www.example.org", labelled.Url);

            // A label that is itself an address (here with a full-width dot) is refused, so the plain address is shown.
            var spoof = SlUrlMatcher.FindAll("[http://evil.example.org secondlife\uFF0Ecom]");
            Assert.DoesNotContain(spoof, match => match.Kind == SlUrlKind.HttpLabel);
        }

        [Fact]
        public void ObjectImLinkCarriesNameAndLocation()
        {
            var match = Assert.Single(SlUrlMatcher.FindAll(
                "secondlife:///app/objectim/7bcd7864-da6b-e43f-4486-91d28a28d95b?name=Ball%20Thing&owner=3de548e1-57be-cfea-2b78-83ae3ad95998&slurl=Ahern/200/200/30/&groupowned=1 rest"));
            Assert.Equal(SlUrlKind.ObjectIm, match.Kind);
            Assert.Equal("Ball Thing", match.Label);
            Assert.Equal("Ahern/200/200/30/", match.Location);
        }

        [Fact]
        public void EmailWithEmptyUserNameEndsTheScan()
        {
            Assert.Empty(SlUrlMatcher.FindAll("see @http://example.com and http://example.org"));
            Assert.Single(SlUrlMatcher.FindAll("@foo.com and http://example.com"));
        }

        [Fact]
        public void LongHostWithoutADotDoesNotHang()
        {
            var text = "http://" + new string('a', 20000) + "!";
            var started = System.Diagnostics.Stopwatch.StartNew();
            Assert.Empty(SlUrlMatcher.FindAll(text));
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(2));
        }

        [Fact]
        public void KeybindingLinksShowTheBoundKeysOfTheCurrentMode()
        {
            // LLUrlEntryKeybinding::getLabel: "<control label>: <bindings>", bindings from key_bindings.xml listed in
            // reverse of the mask-sorted order, joined by " | ".
            var forward = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/push_forward"));
            Assert.Equal(SlUrlKind.Keybinding, forward.Kind);
            Assert.Equal("Move Forward: Up | W", SlUrlMatcher.ResolveLabel(forward, null));

            var spin = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/spin_over"));
            Assert.Equal("Camera Spin Over: Alt+E | Alt+PgUp | Ctrl+Alt+Up | Ctrl+Alt+W", SlUrlMatcher.ResolveLabel(spin, null));

            // An explicit mode wins over the viewer's; an unbound control keeps the label with nothing after it.
            var sitting = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/walk_to?mode=sitting"));
            Assert.Equal("Walk to: ", SlUrlMatcher.ResolveLabel(sitting, new Names()));

            var unknown = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/not_a_control"));
            Assert.Equal("not_a_control: ", SlUrlMatcher.ResolveLabel(unknown, null));
            Assert.Equal("secondlife:///app/keybinding/not_a_control", unknown.Tooltip);
        }

        [Fact]
        public void KeybindingLabelsFollowTheViewerMode()
        {
            var turn = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/turn_left"));
            Assert.Equal("Left: Left | A", SlUrlMatcher.ResolveLabel(turn, null));
            // In mouselook A and Left strafe instead of turning (key_bindings.xml first_person).
            Assert.Equal("Left: ", SlUrlMatcher.ResolveLabel(turn, new Names { Mode = "first_person" }));
            var strafe = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/keybinding/slide_left"));
            Assert.Equal("Strafe Left: Left | A", SlUrlMatcher.ResolveLabel(strafe, new Names { Mode = "first_person" }));
        }

        [Fact]
        public void GameControllerLinksWithoutADeviceFallBackToKeys()
        {
            var button = Assert.Single(SlUrlMatcher.FindAll("secondlife:///app/gamecontroller/BUTTON_A"));
            Assert.Equal(SlUrlKind.GameController, button.Kind);
            Assert.Equal("Unbound Control: button_a", SlUrlMatcher.ResolveLabel(button, null));
        }

        private sealed class Names : ISlUrlNameSource
        {
            public string Mode { get; init; } = "third_person";

            public string KeyboardMode => Mode;

            public string? FindAgentName(Guid agentId, SlUrlLabelLookup form)
            {
                return form switch
                {
                    SlUrlLabelLookup.AgentCompleteName => "Cerise (cerise.sorbet)",
                    SlUrlLabelLookup.AgentUserName => "cerise.sorbet",
                    SlUrlLabelLookup.AgentDisplayName => "Cerise",
                    _ => "Cerise Sorbet",
                };
            }

            public string? FindGroupName(Guid groupId) => "Bad Group";

            public string? FindExperienceName(Guid experienceId) => null;

            public string? FindParcelLabel(Guid parcelId) => null;
        }

        [Fact]
        public void TextBuiltToStallThePatternsIsScannedQuickly()
        {
            // Took 14 seconds with the official IPv6 pattern run again after every link.
            var text = string.Concat(Enumerable.Repeat("a@b.co ", 130)) + "http://[" + new string(':', 60);
            SlUrlMatcher.FindAll(text);
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Assert.Equal(130, SlUrlMatcher.FindAll(text).Count);

            Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
        }

        [Fact]
        public void OneTextCannotUseMoreThanTheScanBudget()
        {
            var text = string.Concat(Enumerable.Repeat("[http://a.b ", 1400)) + "]";
            var clock = System.Diagnostics.Stopwatch.StartNew();

            SlUrlMatcher.FindAll(text);

            Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);
        }

        [Fact]
        public void LinksOfDifferentKindsKeepTheirOrderAndPlace()
        {
            const string text = "a@b.co http://x.org/1 a@c.co [http://y.org site] secondlife:///app/chat/5/hi http://x.org/2";
            var matches = SlUrlMatcher.FindAll(text);

            Assert.Equal(
                ["a@b.co", "http://x.org/1", "a@c.co", "[http://y.org site]", "secondlife:///app/chat/5/hi", "http://x.org/2"],
                matches.Select(match => text[match.Start..match.End]));
        }
    }
}

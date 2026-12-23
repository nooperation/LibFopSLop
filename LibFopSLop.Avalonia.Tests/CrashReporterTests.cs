using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class CrashReporterTests
    {
        private static CrashReportScrubber Scrubber()
        {
            return new CrashReportScrubber(
                [
                    ("Avery Quillfeather", "avatar-name"),
                    ("avery.quillfeather", "avatar-name"),
                    ("Avery", "avatar-name"),
                    ("Quillfeather", "avatar-name"),
                    ("3f2504e0-4f89-11d3-9a0c-0305e82c3301", "agent-id"),
                ],
                userProfile: @"C:\Users\somebody",
                userName: "somebody",
                machineName: "WORKBOX");
        }

        [Fact]
        public void RegisteredNamesAndIdentifiersAreReplacedAsWholeWords()
        {
            var scrubbed = Scrubber().Scrub("Signing in as Avery Quillfeather (avery.quillfeather), agent 3F2504E0-4F89-11D3-9A0C-0305E82C3301; Averyville stays.");

            Assert.Equal("Signing in as <avatar-name> (<avatar-name>), agent <agent-id>; Averyville stays.", scrubbed);
        }

        [Fact]
        public void HomeDirectoryUserAndMachineNamesAreRemoved()
        {
            var scrubbed = Scrubber().Scrub(@"Could not open C:\Users\somebody\AppData\Local\LibFopSLop\viewer\settings.json on WORKBOX for somebody (c:/users/somebody/x)");

            Assert.Equal(@"Could not open ~\AppData\Local\LibFopSLop\viewer\settings.json on <machine> for <user> (~/x)", scrubbed);
        }

        [Fact]
        public void StackFramePathsStartAtTheProjectFolder()
        {
            var scrubbed = Scrubber().Scrub(@"at LibFopSLop.Client.ClientSession.Send() in C:\Users\somebody\source\repos\LibFopSLop\LibFopSLop.Client\ClientSession.cs:line 12");

            Assert.Equal(@"at LibFopSLop.Client.ClientSession.Send() in LibFopSLop.Client\ClientSession.cs:line 12", scrubbed);
        }

        [Fact]
        public void CapabilityUrlsKeepOnlyTheHost()
        {
            var scrubbed = Scrubber().Scrub("GET https://simhost-0123.agni.secondlife.io:12043/cap/0f0e0d0c-1111-2222-3333-444455556666?x=1 failed; see http://example.org and wss://user:secret@voice.example.org/session/abc");

            Assert.Equal("GET https://simhost-0123.agni.secondlife.io:12043/<redacted> failed; see http://example.org and wss://voice.example.org/<redacted>", scrubbed);
        }

        [Fact]
        public void AddressesAreRemovedButVersionsAndLoopbackStay()
        {
            var scrubbed = Scrubber().Scrub("endpoint 54.186.12.7:13005, local 127.0.0.1:18767, Version=12.2.1.0, driver D3D11-32.0.101.6079, mail someone@example.org");

            Assert.Equal("endpoint <ip>:13005, local 127.0.0.1:18767, Version=12.2.1.0, driver D3D11-32.0.101.6079, mail <email>", scrubbed);
        }

        [Fact]
        public void UuidsAreNumberedSoTheSameOneReadsTheSame()
        {
            var scrubbed = Scrubber().Scrub("mesh 11111111-2222-3333-4444-555555555555 on 99999999-2222-3333-4444-555555555555, again 11111111-2222-3333-4444-555555555555, none 00000000-0000-0000-0000-000000000000");

            Assert.Equal("mesh <uuid-1> on <uuid-2>, again <uuid-1>, none <uuid-zero>", scrubbed);
        }

        [Fact]
        public void EnvironmentValuesThatCouldNameSomethingAreWithheld()
        {
            Assert.Equal("1", CrashReporter.EnvironmentValue("LIBFOPSLOP_LATE_SKY", "1"));
            Assert.Equal("lowlatency", CrashReporter.EnvironmentValue("LIBFOPSLOP_COMPOSITION", "lowlatency"));
            Assert.Equal("(set)", CrashReporter.EnvironmentValue("LIBFOPSLOP_DIAGNOSTICS_TOKEN", "abc"));
            Assert.Equal("(set)", CrashReporter.EnvironmentValue("LIBFOPSLOP_VIEWER_TEST_USER", "avery"));
            Assert.Equal("(set)", CrashReporter.EnvironmentValue("LIBFOPSLOP_VIEWER_TEST_START", "Ahern/1/2/3"));
            Assert.Equal("(set)", CrashReporter.EnvironmentValue("LIBFOPSLOP_SOMETHING", @"C:\somewhere"));
            Assert.Equal("(empty)", CrashReporter.EnvironmentValue("LIBFOPSLOP_SOMETHING", ""));
        }

        [Fact]
        public void MessagesThatDifferOnlyInNamesAndNumbersShareAShape()
        {
            var first = CrashReporter.MessageShape(@"Could not find file 'C:\cache\mesh-84f73c6981d917e46905645a8b000a4a.asset'.");
            var second = CrashReporter.MessageShape(@"Could not find file 'C:\cache\texture-156416e99747958a9fe300f6599a95d0.asset'.");

            Assert.Equal(first, second);
            Assert.Equal(CrashReporter.MessageShape("Frame 12 of 40 failed (0x80131509)"), CrashReporter.MessageShape("Frame 7 of 2213 failed (0x80004005)"));
            Assert.NotEqual(CrashReporter.MessageShape("The region has no capability grants yet."), CrashReporter.MessageShape("No active region capabilities."));
            Assert.NotEqual(CrashReporter.MessageShape("bad face"), CrashReporter.MessageShape("dead beef"));
        }

        [Fact]
        public void TheHeadCarriesTheExceptionChainWithScrubbedText()
        {
            Exception thrown;
            try
            {
                try
                {
                    throw new InvalidOperationException("Sending a viewer effect requires a ready session.");
                }
                catch (InvalidOperationException inner)
                {
                    throw new AggregateException("Frame update failed for Avery Quillfeather", inner);
                }
            }
            catch (AggregateException outer)
            {
                thrown = outer;
            }

            var head = CrashReporter.BuildHead("ui-thread", thrown, terminating: false, note: null, DateTimeOffset.UnixEpoch, Scrubber());

            Assert.Contains("kind: ui-thread", head, StringComparison.Ordinal);
            Assert.Contains("System.AggregateException: Frame update failed for <avatar-name>", head, StringComparison.Ordinal);
            Assert.Contains("inner 0: System.InvalidOperationException: Sending a viewer effect requires a ready session.", head, StringComparison.Ordinal);
            Assert.Contains(nameof(TheHeadCarriesTheExceptionChainWithScrubbedText), head, StringComparison.Ordinal);
            Assert.DoesNotContain("Quillfeather", head, StringComparison.Ordinal);
        }

        [Fact]
        public void TheBodyListsBreadcrumbsEventsAndSections()
        {
            var marker = $"marker-{Guid.NewGuid():N}";
            CrashReporter.Breadcrumb("region", $"Transition started {marker}.");
            CrashReporter.Breadcrumb("region", $"Entered {marker}.");
            CrashReporter.Breadcrumb("region", $"Entered {marker}.");
            for (var index = 0; index < 5; index++)
            {
                CrashReporter.CountEvent(typeof(CrashReporterTests));
            }

            for (var index = 0; index < 400; index++)
            {
                // Streaming activity has its own ring: it must not push the breadcrumbs above out.
                CrashReporter.Activity("frame-hitch", $"Frame interval {index}.5 ms {marker}.");
            }

            var body = CrashReporter.BuildBody(Scrubber(), [("Session", "state: Connected\nagent of Avery Quillfeather")]);

            Assert.Contains($"[frame-hitch] Frame interval 0.5 ms {marker}. +399", body, StringComparison.Ordinal);
            Assert.Contains($"{nameof(CrashReporterTests)} +4", body, StringComparison.Ordinal);

            Assert.Contains("== Session ==", body, StringComparison.Ordinal);
            Assert.Contains("agent of <avatar-name>", body, StringComparison.Ordinal);
            var started = body.IndexOf($"[region] Transition started {marker}.", StringComparison.Ordinal);
            var entered = body.IndexOf($"[region] Entered {marker}. (x2)", StringComparison.Ordinal);
            Assert.True(started >= 0 && entered > started, body);
            // One line for the type, the other four counted, and the total.
            Assert.Contains($"{nameof(CrashReporterTests)} 5", body, StringComparison.Ordinal);
            Assert.Contains("== System ==", body, StringComparison.Ordinal);
            Assert.Contains("processors:", body, StringComparison.Ordinal);
        }

        [Fact]
        public void AReportIsWrittenReadBackAndRepeatsOfASurvivedFaultShareIt()
        {
            var previous = CrashReporter.DirectoryOverride;
            var directory = Path.Combine(Path.GetTempPath(), $"libfopslop-crash-{Guid.NewGuid():N}");
            CrashReporter.DirectoryOverride = directory;
            try
            {
                Exception thrown;
                try
                {
                    throw new NotSupportedException($"Crash reporter test {Guid.NewGuid():N}");
                }
                catch (NotSupportedException exception)
                {
                    thrown = exception;
                }

                var reported = new List<string>();
                void OnReported(string kind, string path) => reported.Add($"{kind}|{path}");
                CrashReporter.Reported += OnReported;
                string? first;
                string? second;
                try
                {
                    first = CrashReporter.Report("ui-thread", thrown, terminating: false);
                    second = CrashReporter.Report("ui-thread", thrown, terminating: false);
                }
                finally
                {
                    CrashReporter.Reported -= OnReported;
                }

                Assert.NotNull(first);
                Assert.Equal(first, second);
                Assert.Single(Directory.GetFiles(directory, "crash-*.txt"));
                Assert.Equal($"ui-thread|{first}", Assert.Single(reported));
                var text = CrashReporter.ReadLatest(out var latest);
                Assert.Equal(first, latest);
                Assert.NotNull(text);
                Assert.StartsWith("LibFopSLop viewer crash report", text, StringComparison.Ordinal);
                Assert.Contains("System.NotSupportedException: Crash reporter test", text, StringComparison.Ordinal);
                Assert.Contains("== Breadcrumbs", text, StringComparison.Ordinal);
                Assert.DoesNotContain("was not written", text, StringComparison.Ordinal);
                Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                CrashReporter.DirectoryOverride = previous;
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }

        [Fact]
        public void SettingsSectionListsOnlyChangedSwitchesAndNumbers()
        {
            var changed = new ViewerSettings { WorldLiteMode = true, WorldDrawDistance = 64 };

            var text = MainViewModel.DescribeChangedSettings(changed, new ViewerSettings());

            Assert.Equal("changed from the defaults: WorldDrawDistance=64, WorldLiteMode=True", text);
            Assert.Equal("all switches and numbers are at their defaults", MainViewModel.DescribeChangedSettings(new ViewerSettings(), new ViewerSettings()));
        }

        [Fact]
        public void RegionHandlesReadAsGridCoordinates()
        {
            Assert.Equal("grid (1000, 1002)", MainViewModel.DescribeRegionHandle(((ulong)(1000 * 256) << 32) | (ulong)(1002 * 256)));
            Assert.Equal("(no region)", MainViewModel.DescribeRegionHandle(0));
        }
    }
}

using System.Text.Json;
using System.Runtime.Versioning;
using LibFopSLop.Cli;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.LiveTests
{
    internal static class Program
    {
        [SupportedOSPlatform("windows")]
        public static async Task<int> Main(string[] args)
        {
            var botCount = args switch
            {
                [] or ["--bots", "1"] => 1,
                ["--bots", "2"] => 2,
                _ => 0,
            };

            if (botCount == 0)
            {
                Console.Error.WriteLine("Usage: LibFopSLop.LiveTests [--bots 1|2]");
                return 2;
            }
            if (OperatingSystem.IsWindows() == false)
            {
                WriteStatus("failure", "SmokeCredentialProtectionRequiresWindows");
                return 2;
            }

            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(65 * botCount));

            void Cancel(object? sender, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                shutdown.Cancel();
            }

            Console.CancelKeyPress += Cancel;
            try
            {
                return await RunAsync(botCount, shutdown.Token);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested == true)
            {
                WriteStatus("failure", "LiveTestCanceledOrTimedOut");
                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= Cancel;
            }
        }

        [SupportedOSPlatform("windows")]
        private static async Task<int> RunAsync(int botCount, CancellationToken token)
        {
            var settings = await SmokeCredentials.ReadSmokeProfilesAsync(botCount == 2, false, token);
            if (settings.Error is not null)
            {
                WriteStatus("failure", settings.Error);
                return 2;
            }
            if (settings.Migrated == true)
            {
                WriteStatus("credentials", "SmokeCredentialsProtected");
            }

            var first = settings.First;
            var second = settings.Second;
            if (first is null || (botCount == 2 && second is null))
            {
                WriteStatus("failure", "SmokeCredentialsMissingOrInvalid");
                return 2;
            }

            SmokeClientProfile[] profiles = second is null ? [first] : [first, second];
            if (second is not null
                && string.Equals(SmokeCredentials.NormalizeAccountName(first.Username), SmokeCredentials.NormalizeAccountName(second.Username), StringComparison.OrdinalIgnoreCase) == true)
            {
                WriteStatus("failure", "LiveTestRequiresDistinctAccounts");
                return 2;
            }

            var clients = profiles.Select(_ => new SecondLifeClient()).ToArray();
            var observers = clients.Select((client, index) => ObserveAsync(client, index + 1)).ToArray();
            var activeBot = 1;
            var passed = false;
            LogoutOutcome[] outcomes;

            try
            {
                for (var index = 0; index < clients.Length; index++)
                {
                    activeBot = index + 1;
                    var profile = profiles[index];
                    await clients[index].ConnectAsync(profile.Username, profile.Credential, profile.Location ?? "last", token);
                    WriteStatus("ready", "RegionEntered", activeBot);
                }

                await RunExperimentAsync(clients[0], clients.Length == 2 ? clients[1] : null, token);
                token.ThrowIfCancellationRequested();
                passed = true;
            }
            catch (ConnectionException error)
            {
                WriteStatus("startup-result", error.Code, activeBot);
            }
            catch (GridException error)
            {
                WriteStatus("failure", error.Code.ToString(), activeBot, error.HttpStatus, error.RequestError?.ToString());
            }
            finally
            {
                outcomes = await Task.WhenAll(clients.Select((client, index) => CloseAsync(client, observers[index], index + 1)));
            }

            var succeeded = passed && outcomes.All(outcome => outcome == LogoutOutcome.PeerConfirmed);
            WriteStatus("result", succeeded ? "Passed" : "Failed");
            return succeeded ? 0 : 1;
        }

        private static Task RunExperimentAsync(SecondLifeClient first, SecondLifeClient? second, CancellationToken token)
        {
            // Temporary experiments go here; both requested bots have completed region entry.
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        private static async Task ObserveAsync(SecondLifeClient client, int bot)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
                switch (update)
                {
                    case ConnectionEvent connection:
                        WriteStatus("stage", connection.Stage.ToString(), bot);
                        break;
                    case ConnectionFailureEvent failure:
                        WriteStatus("failure", failure.Code, bot, failure.HttpStatus, failure.HttpRequestError?.ToString(), failure.SocketError?.ToString());
                        break;
                    case LogoutEvent logout:
                        WriteStatus("logout", logout.Outcome.ToString(), bot);
                        break;
                }
            }
        }

        private static async Task<LogoutOutcome> CloseAsync(SecondLifeClient client, Task observer, int bot)
        {
            LogoutOutcome outcome;
            try
            {
                outcome = await client.DisconnectAsync();
            }
            finally
            {
                await client.DisposeAsync();
                await observer;
            }

            WriteStatus("logout-result", outcome.ToString(), bot);
            return outcome;
        }

        private static void WriteStatus(string kind, string code, int? bot = null, int? httpStatus = null, string? httpError = null, string? socketError = null)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind,
                code,
                bot,
                httpStatus,
                httpError,
                socketError,
            }));
        }
    }
}

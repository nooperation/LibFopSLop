using System.Diagnostics;
using System.Numerics;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private const string DisplayNameTarget = "Beep Boop";
        private const string DisplayNameAccount = "nopbot Resident";

        private static async Task<int> VerifyDisplayNameAsync(SmokeClientProfile first, SmokeClientProfile second, bool write,
            CancellationToken token)
        {
            if (!IsDisplayNameAccount(second.Username) || IsDisplayNameAccount(first.Username))
            {
                WriteSmokeEvent("failure", "DisplayNameRequiresNopbotAsSecondClient");
                return 2;
            }

            var timer = Stopwatch.StartNew();
            var observer = new SecondLifeClient(receiveNearbyChat: false, enableDisplayNames: true);
            var setter = new SecondLifeClient(receiveNearbyChat: false, enableDisplayNames: true);
            var observed = new TaskCompletionSource<AvatarDisplayNameUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observerEvents = ObserveDisplayNamesAsync(observer, 1, timer, observed);
            var setterEvents = ObserveDisplayNamesAsync(setter, 2, timer, null);
            var role = 1;
            var passed = false;
            LogoutOutcome[] logouts;
            try
            {
                await observer.ConnectAsync(first.Username, first.Credential, first.Location!, token);
                role = 2;
                await setter.ConnectAsync(second.Username, second.Credential, second.Location!, token);

                using var preflight = CancellationTokenSource.CreateLinkedTokenSource(token);
                preflight.CancelAfter(TimeSpan.FromSeconds(55));
                var names = await Task.WhenAll(observer.GetOwnDisplayNameAsync(preflight.Token), setter.GetOwnDisplayNameAsync(preflight.Token));
                var before = names[1].Name;
                var block = GetDisplayNamePreflightBlock(names[0], names[1]);
                if (block is not null)
                {
                    WriteSmokeEvent("display-name", block, elapsedMs: timer.ElapsedMilliseconds, client: 2);
                }
                else
                {
                    WriteSmokeEvent("display-name", "DisplayNamePreflightPassed", elapsedMs: timer.ElapsedMilliseconds, client: 2);
                    if (write)
                    {
                        var result = await setter.SetDisplayNameAsync(DisplayNameTarget, token);
                        WriteSmokeEvent("display-name", result.Outcome.ToString(), elapsedMs: timer.ElapsedMilliseconds, httpStatus: result.Status, client: 2);
                        if (result.Outcome == DisplayNameChangeOutcome.Confirmed)
                        {
                            var update = await observed.Task.WaitAsync(TimeSpan.FromSeconds(35), token);
                            passed = update.Name.AgentId == before.AgentId && update.OldDisplayName == before.DisplayName;
                            WriteSmokeEvent("display-name", passed ? "ObserverReceivedUpdate" : "ObserverUpdateMismatch",
                                elapsedMs: timer.ElapsedMilliseconds, client: 1);
                        }
                    }
                    else
                    {
                        passed = true;
                    }
                }
            }
            catch (ConnectionException error)
            {
                WriteSmokeEvent("failure", error.Code, error.Stage, timer.ElapsedMilliseconds, client: role);
            }
            catch (GridException error)
            {
                WriteSmokeEvent("display-name", error.Code.ToString(), elapsedMs: timer.ElapsedMilliseconds, httpStatus: error.HttpStatus,
                    httpError: error.RequestError?.ToString());
            }
            catch (TimeoutException)
            {
                WriteSmokeEvent("display-name", "ObserverUpdateTimedOut", elapsedMs: timer.ElapsedMilliseconds, client: 1);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                WriteSmokeEvent("display-name", "DisplayNamePreflightCanceledOrTimedOut", elapsedMs: timer.ElapsedMilliseconds);
            }
            finally
            {
                logouts = await Task.WhenAll(CloseChatCheckClientAsync(observer, observerEvents, 1, timer),
                    CloseChatCheckClientAsync(setter, setterEvents, 2, timer));
            }

            var succeeded = passed && logouts.All(outcome => outcome == LogoutOutcome.PeerConfirmed);
            return succeeded ? 0 : 1;
        }

        private static string? GetDisplayNamePreflightBlock(DisplayNameSessionInfo observer, DisplayNameSessionInfo setter)
        {
            if (!IsDisplayNameAccount(setter.Name.Username) || observer.Name.AgentId == setter.Name.AgentId)
            {
                return "DisplayNameAccountMismatch";
            }

            if (observer.RegionHandle != setter.RegionHandle || Vector3.Distance(observer.Position, setter.Position) > 20f)
            {
                return "DisplayNameClientsNotNearby";
            }

            if (!setter.CanSet)
            {
                return "SetDisplayNameCapabilityMissing";
            }

            if (setter.Name.DisplayName == DisplayNameTarget)
            {
                return "DisplayNameAlreadyCurrent";
            }

            if (setter.Name.NextUpdate is not { } nextUpdate)
            {
                return "DisplayNameEligibilityUnknown";
            }

            if (nextUpdate > DateTimeOffset.UtcNow)
            {
                return "DisplayNameCooldown";
            }

            return null;
        }

        private static async Task ObserveDisplayNamesAsync(SecondLifeClient client, int role, Stopwatch timer,
            TaskCompletionSource<AvatarDisplayNameUpdate>? observed)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
                WriteSmokeUpdate(update, timer.ElapsedMilliseconds, role);
                switch (update)
                {
                    case DisplayNameDiagnosticEvent diagnostic:
                        WriteSmokeEvent("display-name", diagnostic.Code, elapsedMs: timer.ElapsedMilliseconds, httpStatus: diagnostic.HttpStatus, client: role);
                        break;
                    case DisplayNameUpdatedEvent name when name.Update.Name.DisplayName == DisplayNameTarget && IsDisplayNameAccount(name.Update.Name.Username):
                        observed?.TrySetResult(name.Update);
                        break;
                }
            }
        }

        private static bool IsDisplayNameAccount(string username)
        {
            return string.Equals(NormalizeChatAccount(username), DisplayNameAccount, StringComparison.OrdinalIgnoreCase);
        }
    }
}
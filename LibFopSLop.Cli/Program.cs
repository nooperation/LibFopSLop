using System.Security;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        public static async Task<int> Main(string[] args)
        {
            var verifyMessaging = args is ["--live-smoke-test", "--verify-messaging"];
            var verifyAvatar = args is ["--live-smoke-test", "--verify-avatar"];
            var verifyMovement = args is ["--live-smoke-test", "--verify-movement"];
            var verifyJump = args is ["--live-smoke-test", "--verify-jump"];
            var verifyInventory = args is ["--live-smoke-test", "--verify-inventory"];
            var verifyInventoryManagement = args is ["--live-smoke-test", "--verify-inventory-management"];
            var verifyGroupAdministration = args is ["--live-smoke-test", "--verify-group-administration"];
            var verifyGroups = verifyGroupAdministration || args is ["--live-smoke-test", "--verify-groups"];
            var verifyChat = verifyMessaging || args is ["--live-smoke-test", "--verify-chat"];
            var verifyName = args is ["--live-smoke-test", "--verify-display-name", "Beep Boop"];
            var namePreflight = args is ["--live-smoke-test", "--check-display-name"];
            var twoClients = verifyChat || verifyName || namePreflight || verifyGroups;
            var protectOnly = args is ["--live-smoke-test", "--protect-credentials"];
            var expectedRegion = args is ["--live-smoke-test", "--verify-start-region", var region] ? region : null;
            var diagnostics = twoClients || protectOnly || verifyAvatar || verifyMovement || verifyJump || verifyInventory || verifyInventoryManagement
                || expectedRegion is not null || args is ["--live-smoke-test", "--diagnostic-json"];
            var smoke = diagnostics || args is ["--live-smoke-test"];
            var chatStatus = args is ["--chat-status"];
            if (args.Length != 0 && !smoke && !chatStatus)
            {
                Console.Error.WriteLine("Usage: LibFopSLop.Cli [--chat-status | --live-smoke-test [--diagnostic-json | --verify-start-region \"Region Name\" | --verify-avatar | --verify-movement | --verify-jump | --verify-inventory | --verify-inventory-management | --verify-chat | --verify-messaging | --verify-groups | --verify-group-administration | --protect-credentials | --check-display-name | --verify-display-name \"Beep Boop\"]]");
                return 2;
            }

            using var shutdown = new CancellationTokenSource();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var close = new ConsoleCloseRegistration(shutdown, finished.Task);
            if (smoke)
            {
                var timeoutSeconds = 65;
                if (verifyName || namePreflight)
                {
                    timeoutSeconds = 220;
                }
                else if (twoClients)
                {
                    timeoutSeconds = verifyMessaging || verifyGroups ? 240 : 130;
                }
                else if (verifyInventoryManagement == true)
                {
                    timeoutSeconds = 180;
                }

                shutdown.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            }

            void cancel(object? _, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                shutdown.Cancel();
            }

            Console.CancelKeyPress += cancel;
            try
            {
                if (smoke)
                {
                    return await RunSmokeAsync(
                        diagnostics, twoClients, protectOnly, verifyName, namePreflight, verifyMessaging, verifyGroups, verifyAvatar, verifyMovement, verifyJump,
                        verifyInventory, verifyInventoryManagement, verifyGroupAdministration, expectedRegion, shutdown.Token);
                }

                return await RunInteractiveAsync(chatStatus, shutdown.Token);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
                if (diagnostics)
                {
                    WriteSmokeEvent("canceled", "SmokeCanceledOrTimedOut");
                }
                else
                {
                    Console.Error.WriteLine(smoke ? "Smoke test canceled or deadline exceeded." : "Canceled.");
                }

                return smoke ? 1 : 130;
            }
            catch (IOException)
            {
                if (diagnostics)
                {
                    WriteSmokeEvent("failure", "ConsoleIoFailed");
                }
                else
                {
                    Console.Error.WriteLine("Console I/O failed.");
                }

                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
                finished.TrySetResult();
            }
        }

        private static async Task<int> RunSmokeAsync(
            bool diagnostics,
            bool twoClients,
            bool protectOnly,
            bool verifyName,
            bool namePreflight,
            bool verifyMessaging,
            bool verifyGroups,
            bool verifyAvatar,
            bool verifyMovement,
            bool verifyJump,
            bool verifyInventory,
            bool verifyInventoryManagement,
            bool verifyGroupAdministration,
            string? expectedRegion,
            CancellationToken token)
        {
            if (!OperatingSystem.IsWindows())
            {
                return ReportSmokeSettingsFailure("SmokeCredentialProtectionRequiresWindows", diagnostics);
            }

            var result = await SmokeCredentials.ReadSmokeProfilesAsync(twoClients, protectOnly, token);
            if (result.Error is not null)
            {
                return ReportSmokeSettingsFailure(result.Error, diagnostics);
            }

            if (result.Migrated)
            {
                if (diagnostics)
                {
                    WriteSmokeEvent("credentials", "SmokeCredentialsProtected");
                }
                else
                {
                    Console.WriteLine("Smoke credentials protected for the current Windows user.");
                }
            }

            if (protectOnly)
            {
                if (!result.Migrated)
                {
                    WriteSmokeEvent("credentials", "SmokeNoPlaintextCredentialsFound");
                }

                return 0;
            }

            var first = result.First;
            var second = result.Second;
            if (first is null || (twoClients && second is null))
            {
                return ReportSmokeSettingsFailure("SmokeCredentialsMissingOrInvalid", diagnostics);
            }

            if (second is not null)
            {
                if (verifyGroups)
                {
                    return await VerifyGroupsAsync(first, second, verifyGroupAdministration, token);
                }

                if (verifyName || namePreflight)
                {
                    return await VerifyDisplayNameAsync(first, second, verifyName, token);
                }

                return await VerifyChatAsync(first, second, verifyMessaging, token);
            }

            if (verifyInventory)
            {
                return await VerifyInventoryAsync(first, token);
            }

            if (verifyInventoryManagement == true)
            {
                return await VerifyInventoryManagementAsync(first, token);
            }

            if (verifyAvatar || verifyMovement || verifyJump)
            {
                return await VerifyAvatarAsync(first, verifyMovement, verifyJump, token);
            }

            return await RunSessionAsync(first.Username, first.Credential, first.Location ?? "last", true, token, diagnostics, expectedRegion: expectedRegion);
        }

        private static int ReportSmokeSettingsFailure(string code, bool diagnostics)
        {
            if (diagnostics)
            {
                WriteSmokeEvent("failure", code);
            }
            else
            {
                Console.Error.WriteLine($"Smoke settings could not be used ({code}). See the README for smoke credential setup.");
            }

            return 2;
        }

        private static async Task<int> RunInteractiveAsync(bool chatStatus, CancellationToken token)
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Interactive login requires a terminal for hidden password entry.");
                return 2;
            }

            Console.Write("Username: ");
            var username = await ReadLineAsync(token);
            Console.Write("Password: ");
            var credential = await ReadPasswordAsync(token);
            Console.Write("Start (last, home, or Region/X/Y/Z; default last): ");
            var start = await ReadLineAsync(token);
            if (string.IsNullOrWhiteSpace(username) || credential is null)
            {
                Console.Error.WriteLine("Username and password are required.");
                return 2;
            }

            var startLocation = string.IsNullOrWhiteSpace(start) ? "last" : start;
            return await RunSessionAsync(username, credential, startLocation, false, token, chatStatus: chatStatus);
        }

        private static async Task<int> RunSessionAsync(
            string username,
            LoginCredential credential,
            string start,
            bool smoke,
            CancellationToken token,
            bool diagnostics = false,
            bool chatStatus = false,
            string? expectedRegion = null)
        {
            var client = new SecondLifeClient(receiveNearbyChat: !smoke);
            using var regions = client.Subscribe<RegionEnteredEvent>();
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var display = DisplayAsync(client, closed, diagnostics, chatStatus);
            var entered = false;
            var logout = LogoutOutcome.NotConnected;

            try
            {
                await client.ConnectAsync(username, credential, start, token);
                entered = true;
                if (expectedRegion is not null)
                {
                    await using var observations = regions.ReadAllAsync(token).GetAsyncEnumerator(token);
                    entered = await observations.MoveNextAsync();
                    if (entered == false)
                    {
                        WriteSmokeEvent("failure", "RegionNotObserved", client: 1);
                    }
                    else
                    {
                        var observed = observations.Current;
                        entered = string.Equals(observed.Name, expectedRegion, StringComparison.Ordinal);
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "start-region",
                            code = entered ? "RegionMatched" : "RegionMismatch",
                            client = 1,
                            region = DisplayText(observed.Name),
                        }));
                    }
                }

                if (!smoke)
                {
                    Console.WriteLine("Type nearby chat, /movement for controls, or /quit to log out.");
                    await RunInputAsync(client, closed.Task, token);
                }
            }
            catch (ConnectionException error)
            {
                // Actor failures are reported by the event consumer, with their diagnostic snapshot.
                if (error.Code is "SessionClosed" or "DisconnectedDuringStartup")
                {
                    if (diagnostics)
                    {
                        WriteSmokeEvent("failure", error.Code, error.Stage);
                    }
                    else
                    {
                        Console.Error.WriteLine($"Connection failed at {error.Stage}: {error.Code}.");
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (diagnostics)
                {
                    WriteSmokeEvent("canceled", "SmokeCanceledOrTimedOut");
                }
                else if (smoke || !entered)
                {
                    Console.Error.WriteLine(smoke ? "Smoke test canceled or deadline exceeded." : "Startup canceled.");
                }
            }
            finally
            {
                try
                {
                    // The client owns the six-second logout deadline, even after Ctrl+C.
                    logout = await client.DisconnectAsync();
                }
                finally
                {
                    await client.DisposeAsync();
                    await display;
                }
            }

            var succeeded = entered && logout == LogoutOutcome.PeerConfirmed && (!smoke || !token.IsCancellationRequested);
            return succeeded ? 0 : 1;
        }

        private static async Task RunInputAsync(SecondLifeClient client, Task closed, CancellationToken token)
        {
            while (!closed.IsCompleted)
            {
                var input = ReadLineAsync(token);
                if (await Task.WhenAny(input, closed) == closed)
                {
                    return;
                }

                var line = await input;
                if (line is null || string.Equals(line.Trim(), "/quit", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (await TryRunMovementCommandAsync(client, line.Trim(), token) || await TryRunInventoryCommandAsync(client, line.Trim(), token))
                {
                    continue;
                }

                try
                {
                    await client.Chat.SendNearbyAsync(line, token);
                }
                catch (ArgumentException)
                {
                    Console.Error.WriteLine("Chat must fit in 1023 UTF-8 bytes and contain no NUL.");
                }
                catch (InvalidOperationException)
                {
                    Console.Error.WriteLine("Chat could not be queued; the session is closing or busy.");
                }
            }
        }

        private static async Task DisplayAsync(SecondLifeClient client, TaskCompletionSource closed, bool diagnostics, bool chatStatus)
        {
            var timer = Stopwatch.StartNew();
            await foreach (var update in client.ReadEventsAsync())
            {
                if (diagnostics)
                {
                    if (update is ConnectionEvent { Stage: ConnectionStage.Closed })
                    {
                        closed.TrySetResult();
                    }

                    WriteSmokeUpdate(update, timer.ElapsedMilliseconds);
                    continue;
                }

                switch (update)
                {
                    case ConnectionEvent { Stage: ConnectionStage.Closed }:
                        closed.TrySetResult();
                        break;
                    case ConnectionEvent connection:
                        Console.WriteLine($"Connection: {connection.Stage}");
                        break;
                    case ConnectionFailureEvent failure:
                        Console.Error.WriteLine($"Session failure at {failure.Stage}: {failure.Code}.");
                        break;
                    case LogoutEvent logout:
                        Console.WriteLine($"Logout: {logout.Outcome}");
                        break;
                    case OutfitInitializationEvent outfit when outfit.Stage != OutfitInitializationStage.Unavailable:
                        Console.WriteLine($"Outfit: {outfit.Stage}");
                        break;
                    case NearbyChatEvent chat:
                        Console.WriteLine($"{DisplayText(chat.SenderName, "(unknown)")}: {DisplayText(chat.Text)}");
                        break;
                    case ChatAcknowledgedEvent acknowledged when chatStatus:
                        Console.WriteLine($"Simulator acknowledged {acknowledged.Count} nearby chat send(s); display is not confirmed.");
                        break;
                    case ChatDeliveryUnconfirmedEvent:
                        Console.Error.WriteLine("A nearby chat message was not acknowledged by the simulator.");
                        break;
                }
            }
        }

        private static void WriteSmokeUpdate(ClientEvent update, long elapsedMs, int? client = null)
        {
            switch (update)
            {
                case ConnectionEvent connection:
                    WriteSmokeEvent("stage", connection.Stage.ToString(), connection.Stage, elapsedMs, client: client);
                    break;
                case ConnectionFailureEvent failure:
                    WriteSmokeEvent(
                        "failure",
                        failure.Code,
                        failure.Stage,
                        elapsedMs,
                        failure.HttpStatus,
                        failure.HttpRequestError?.ToString(),
                        failure.SocketError?.ToString(),
                        failure.Circuit,
                        client);
                    break;
                case LogoutEvent logout:
                    WriteSmokeEvent("logout", logout.Outcome.ToString(), elapsedMs: elapsedMs, circuit: logout.Circuit, client: client);
                    break;
                case CapabilitiesGrantedEvent grants:
                    WriteSmokeEvent("capabilities", "CapabilitiesGranted", elapsedMs: elapsedMs, client: client, count: grants.Names.Count);
                    break;
                case EventQueueDiagnosticEvent queue:
                    WriteSmokeEvent("event-queue", queue.Code, elapsedMs: elapsedMs, httpStatus: queue.HttpStatus, httpError: queue.RequestError?.ToString(), client: client, count: queue.Count);
                    break;
            }
        }

        private static void WriteSmokeEvent(
            string kind,
            string code,
            ConnectionStage? stage = null,
            long? elapsedMs = null,
            int? httpStatus = null,
            string? httpError = null,
            string? socketError = null,
            CircuitObservations? circuit = null,
            int? client = null,
            int? count = null)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind,
                code,
                stage = stage?.ToString(),
                client,
                elapsedMs,
                httpStatus,
                httpError,
                socketError,
                circuit,
                count,
            }));
        }

        private static string DisplayText(string value, string empty = "")
        {
            var sanitized = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                sanitized.Append(char.IsControl(character) ? ' ' : character);
            }

            return sanitized.Length == 0 ? empty : sanitized.ToString();
        }

        private static Task<string?> ReadLineAsync(CancellationToken token)
        {
            return Task.Run(Console.ReadLine, token).WaitAsync(token);
        }

        private static async Task<LoginCredential?> ReadPasswordAsync(CancellationToken token)
        {
            using var password = new SecureString();
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Console.KeyAvailable)
                    {
                        await Task.Delay(25, token);
                        continue;
                    }

                    var key = Console.ReadKey(intercept: true);
                    if (key.Key == ConsoleKey.Enter)
                    {
                        return password.Length == 0 ? null : HashPassword(password);
                    }

                    if (key.Key == ConsoleKey.Backspace && password.Length > 0)
                    {
                        password.RemoveAt(password.Length - 1);
                    }
                    else if (!char.IsControl(key.KeyChar) && password.Length < 65_536)
                    {
                        password.AppendChar(key.KeyChar);
                    }
                }
            }
            finally
            {
                Console.WriteLine();
            }
        }

        private static LoginCredential HashPassword(SecureString password)
        {
            var characters = new char[password.Length];
            var pointer = Marshal.SecureStringToGlobalAllocUnicode(password);
            try
            {
                Marshal.Copy(pointer, characters, 0, characters.Length);
                return LoginCredential.FromPassword(characters);
            }
            finally
            {
                Array.Clear(characters);
                Marshal.ZeroFreeGlobalAllocUnicode(pointer);
            }
        }
    }
}

using System.Security;
using System.Text;
using System.Text.Json;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            var smoke = args is ["--live-smoke-test"];
            if (args.Length != 0 && !smoke)
            {
                Console.Error.WriteLine("Usage: LibFopSLop.Cli [--live-smoke-test]");
                return 2;
            }

            using var shutdown = new CancellationTokenSource();
            if (smoke)
            {
                shutdown.CancelAfter(TimeSpan.FromSeconds(65));
            }

            void cancel(object? _, ConsoleCancelEventArgs args)
            {
                args.Cancel = true;
                shutdown.Cancel();
            }

            Console.CancelKeyPress += cancel;
            try
            {
                return smoke
                    ? await RunSmokeAsync(shutdown.Token)
                    : await RunInteractiveAsync(shutdown.Token);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
                Console.Error.WriteLine(smoke ? "Smoke test canceled or deadline exceeded." : "Canceled.");
                return smoke ? 1 : 130;
            }
            catch (IOException)
            {
                Console.Error.WriteLine("Console I/O failed.");
                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= cancel;
            }
        }

        private static async Task<int> RunSmokeAsync(CancellationToken token)
        {
            var credentials = await ReadSmokeCredentialsAsync(token);
            if (credentials is null)
            {
                Console.Error.WriteLine("Smoke credentials are missing, unreadable, or invalid.");
                return 2;
            }

            return await RunSessionAsync(credentials.Value.Username, credentials.Value.Password, "last", true, token);
        }

        private static async Task<int> RunInteractiveAsync(CancellationToken token)
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Interactive login requires a terminal for hidden password entry.");
                return 2;
            }

            Console.Write("Username: ");
            var username = await ReadLineAsync(token);
            Console.Write("Password: ");
            var password = await ReadPasswordAsync(token);
            Console.Write("Start (last, home, or Region/X/Y/Z; default last): ");
            var start = await ReadLineAsync(token);
            if (string.IsNullOrWhiteSpace(username) || password.Length == 0)
            {
                Console.Error.WriteLine("Username and password are required.");
                return 2;
            }

            return await RunSessionAsync(username, password, string.IsNullOrWhiteSpace(start) ? "last" : start, false, token);
        }

        private static async Task<int> RunSessionAsync(string username, string password, string start, bool smoke, CancellationToken token)
        {
            var client = new SecondLifeClient(receiveNearbyChat: !smoke);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var display = DisplayAsync(client, closed);
            var entered = false;
            var logout = LogoutOutcome.NotConnected;

            try
            {
                await client.ConnectAsync(username, password, start, token);
                entered = true;
                if (!smoke)
                {
                    Console.WriteLine("Type nearby chat, or /quit to log out.");
                    await RunInputAsync(client, closed.Task, token);
                }
            }
            catch (ConnectionException error)
            {
                Console.Error.WriteLine($"Connection failed at {error.Stage}: {error.Code}.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (smoke || !entered)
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

            return entered && logout == LogoutOutcome.PeerConfirmed && (!smoke || !token.IsCancellationRequested) ? 0 : 1;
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

                try
                {
                    await client.SendNearbyChatAsync(line, token);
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

        private static async Task DisplayAsync(SecondLifeClient client, TaskCompletionSource closed)
        {
            await foreach (var update in client.ReadEventsAsync())
            {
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
                    case NearbyChatEvent chat:
                        Console.WriteLine($"{DisplayText(chat.SenderName, "(unknown)")}: {DisplayText(chat.Text)}");
                        break;
                    case ChatDeliveryUnconfirmedEvent:
                        Console.Error.WriteLine("A nearby chat message was not acknowledged by the simulator.");
                        break;
                }
            }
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

        private static async Task<string> ReadPasswordAsync(CancellationToken token)
        {
            var password = new StringBuilder();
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
                        return password.ToString();
                    }

                    if (key.Key == ConsoleKey.Backspace && password.Length > 0)
                    {
                        password.Length--;
                    }
                    else if (!char.IsControl(key.KeyChar))
                    {
                        password.Append(key.KeyChar);
                    }
                }
            }
            finally
            {
                Console.WriteLine();
            }
        }

        private static async Task<(string Username, string Password)?> ReadSmokeCredentialsAsync(CancellationToken token)
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localData))
            {
                return null;
            }

            var path = Path.Combine(localData, "LibFopSLop", "smoke-test.json");
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
                if (stream.Length is < 2 or > 16_384)
                {
                    return null;
                }

                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("username", out var username) || username.ValueKind != JsonValueKind.String ||
                    !root.TryGetProperty("password", out var password) || password.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                var user = username.GetString();
                var secret = password.GetString();
                if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(secret))
                {
                    return null;
                }

                return (user, secret);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException)
            {
                return null;
            }
        }
    }
}

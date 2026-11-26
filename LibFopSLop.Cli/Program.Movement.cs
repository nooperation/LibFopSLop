using System.Globalization;
using LibFopSLop.Client;

namespace LibFopSLop.Cli
{
    internal static partial class Program
    {
        private const string MovementHelp = "Movement: /move <100-5000 ms> <forward|back|left|right|up|down|turn-left|turn-right|look-up|look-down> [...]. "
            + "Use /hold <directions> to keep moving until /stop. Short steps: nudge-forward, nudge-back, nudge-left, nudge-right. "
            + "Other commands: /jump; /run on|off; /fly on|off; /sit (ground); /stand.";

        private static async Task<bool> TryRunMovementCommandAsync(SecondLifeClient client, string line, CancellationToken token)
        {
            if (line.StartsWith('/') == false)
            {
                return false;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var command = parts[0].ToLowerInvariant();
            if (command is not ("/movement" or "/move" or "/hold" or "/jump" or "/stop" or "/run" or "/fly" or "/sit" or "/stand"))
            {
                return false;
            }

            try
            {
                switch (command)
                {
                    case "/move" when TryParseMovement(parts, out var duration, out var controls):
                        await client.Movement.PulseAsync(controls, duration, token);
                        break;
                    case "/hold" when TryParseControls(parts.AsSpan(1), out var held):
                        await client.Movement.SetInputAsync(held, token);
                        break;
                    case "/jump" when parts.Length == 1:
                        await client.Movement.JumpAsync(token);
                        break;
                    case "/stop" when parts.Length == 1:
                        await client.Movement.StopAsync(token);
                        break;
                    case "/run" when parts.Length == 2 && TryParseSwitch(parts[1], out var running):
                        await client.Movement.SetRunningAsync(running, token);
                        break;
                    case "/fly" when parts.Length == 2 && TryParseSwitch(parts[1], out var flying):
                        await client.Movement.SetFlyingAsync(flying, token);
                        break;
                    case "/sit" when parts.Length == 1:
                        await client.Movement.SitOnGroundAsync(token);
                        break;
                    case "/stand" when parts.Length == 1:
                        await client.Movement.StandAsync(token);
                        break;
                    default:
                        Console.WriteLine(MovementHelp);
                        break;
                }
            }
            catch (InvalidOperationException)
            {
                Console.Error.WriteLine("Movement could not be queued; the session is closing or busy.");
            }

            return true;
        }

        private static bool TryParseMovement(string[] parts, out TimeSpan duration, out MovementControls controls)
        {
            controls = MovementControls.None;
            duration = TimeSpan.Zero;
            if (parts.Length < 3 || int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) == false || milliseconds is < 100 or > 5000)
            {
                return false;
            }

            duration = TimeSpan.FromMilliseconds(milliseconds);
            return TryParseControls(parts.AsSpan(2), out controls);
        }

        private static bool TryParseControls(ReadOnlySpan<string> words, out MovementControls controls)
        {
            controls = MovementControls.None;
            if (words.IsEmpty)
            {
                return false;
            }

            foreach (var word in words)
            {
                var control = word.ToLowerInvariant() switch
                {
                    "forward" => MovementControls.Forward,
                    "back" => MovementControls.Backward,
                    "left" => MovementControls.StrafeLeft,
                    "right" => MovementControls.StrafeRight,
                    "up" => MovementControls.Up,
                    "down" => MovementControls.Down,
                    "turn-left" => MovementControls.TurnLeft,
                    "turn-right" => MovementControls.TurnRight,
                    "look-up" => MovementControls.LookUp,
                    "look-down" => MovementControls.LookDown,
                    "nudge-forward" => MovementControls.NudgeForward,
                    "nudge-back" => MovementControls.NudgeBackward,
                    "nudge-left" => MovementControls.NudgeLeft,
                    "nudge-right" => MovementControls.NudgeRight,
                    _ => MovementControls.None,
                };

                if (control == MovementControls.None)
                {
                    return false;
                }

                controls |= control;
            }

            return true;
        }

        private static bool TryParseSwitch(string word, out bool enabled)
        {
            enabled = word.Equals("on", StringComparison.OrdinalIgnoreCase);
            return enabled || word.Equals("off", StringComparison.OrdinalIgnoreCase);
        }
    }
}

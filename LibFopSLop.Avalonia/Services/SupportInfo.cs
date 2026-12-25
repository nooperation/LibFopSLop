using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LibFopSLop.Client;
using Microsoft.Win32;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What a helper asks for first: viewer, place, computer and connection. Names neither the account nor the avatar.</summary>
    public sealed record SupportInfo
    {
        private static readonly string[] s_qualityNames = ["Low", "Balanced", "High", "Ultra"];

        public string? Region { get; init; }
        public System.Numerics.Vector3 Position { get; init; }
        public string? SimulatorVersion { get; init; }
        public string GraphicsCard { get; init; } = string.Empty;
        public long GraphicsMemoryMegabytes { get; init; }
        public long MemoryMegabytes { get; init; }
        public int WindowWidth { get; init; }
        public int WindowHeight { get; init; }
        public double UiScale { get; init; } = 1;
        public int DrawDistance { get; init; }
        public int Quality { get; init; }
        public CircuitHealth? Connection { get; init; }

        /// <summary>The version of this build, without the source revision the compiler adds.</summary>
        public static string ViewerVersion
        {
            get
            {
                var version = typeof(SupportInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
                var revision = version.IndexOf('+');
                return revision < 0 ? version : $"{version[..revision]} ({version[(revision + 1)..Math.Min(version.Length, revision + 9)]})";
            }
        }

        /// <summary>In the order of the official About window (AboutHeader to AboutTraffic, strings.xml), in English for whoever helps.</summary>
        public string ToText(DateTimeOffset now)
        {
            var text = new StringBuilder();
            void Line(FormattableString line) => text.AppendLine(line.ToString(CultureInfo.InvariantCulture));
            Line($"FopSLop Viewer {ViewerVersion}, {RuntimeInformation.ProcessArchitecture}");
            text.AppendLine();
            if (Region is not null)
            {
                Line($"Region: {Region} at {Position.X:0}, {Position.Y:0}, {Position.Z:0}");
            }

            if (string.IsNullOrWhiteSpace(SimulatorVersion) == false)
            {
                Line($"Simulator: {SimulatorVersion}");
            }

            if (Connection is { } health)
            {
                Line($"Ping: {health.PingMilliseconds ?? health.AveragedPingMilliseconds:0} ms");
                Line($"Packets lost: {health.PacketsLost:0} of {health.PacketsIn:0} ({health.PacketLossPercent:0.0} %)");
                text.AppendLine();
            }

            Line($"Processor: {ProcessorName()} ({Environment.ProcessorCount} threads)");
            if (MemoryMegabytes > 0)
            {
                Line($"Memory: {MemoryMegabytes} MB");
            }

            Line($"System: {RuntimeInformation.OSDescription}");
            Line($"Runtime: {RuntimeInformation.FrameworkDescription}");
            Line($"Graphics card: {(GraphicsCard.Length == 0 ? "not known until the 3D view was shown" : GraphicsCard)}");
            if (GraphicsMemoryMegabytes > 0)
            {
                Line($"Graphics memory: {GraphicsMemoryMegabytes} MB");
            }

            text.AppendLine();
            Line($"Window: {WindowWidth}x{WindowHeight}, interface size {UiScale * 100:0} %");
            Line($"Draw distance: {(DrawDistance == 0 ? "by quality" : $"{DrawDistance} m")}");
            Line($"Quality: {s_qualityNames[Math.Clamp(Quality, 0, s_qualityNames.Length - 1)]}");
            text.AppendLine();
            Line($"{now.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
            return text.ToString().TrimEnd();
        }

        private static string ProcessorName()
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                if (key?.GetValue("ProcessorNameString") is string name)
                {
                    return name.Trim();
                }
            }

            return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? RuntimeInformation.OSArchitecture.ToString();
        }
    }
}

using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>How things ran at one moment. A value that could not be measured is not a number.</summary>
    /// <param name="Frames">Frames a second of the World view; none while it is not shown.</param>
    /// <param name="Ping">How long the region takes to answer, in milliseconds.</param>
    /// <param name="Loss">Packets lost since the sample before, in percent.</param>
    /// <param name="RegionFrames">The region's own frames a second, 45 when it is well.</param>
    public readonly record struct LagSample(DateTimeOffset Time, float Frames, float Ping, float Loss, float RegionFrames, string Region)
    {
        public float this[int measure] => measure switch
        {
            0 => Frames,
            1 => Ping,
            2 => Loss,
            _ => RegionFrames,
        };
    }

    /// <summary>One of the four things that are measured, and from where on the lag meter calls it lag (llfloaterlagmeter.cpp).</summary>
    public sealed record LagMeasure(string Title, string Unit, string Column, double Limit, bool IsBadAbove, double LeastScale, int Decimals)
    {
        public static IReadOnlyList<LagMeasure> All { get; } =
        [
            new("Your frames per second", "frames per second", "frames_per_second", LagMeter.ClientWarningFps, false, 30, 0),
            new("Answer time of the region", "ms", "answer_time_ms", LagMeter.PingWarningMilliseconds, true, 200, 0),
            new("Lost packets", "%", "lost_packets_percent", LagMeter.PacketLossWarningPercent, true, 2, 1),
            new("The region's frames per second", "frames per second", "region_frames_per_second", LagMeter.ServerWarningFps, false, 45, 0),
        ];

        public string Text(float value) => float.IsNaN(value) ? "–" : value.ToString("N" + Decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture) + (Unit == "%" ? " %" : " " + Unit);
    }

    /// <summary>The last two hours of <see cref="LagSample"/>, oldest first, so that somebody can look at a lag after it is over.</summary>
    public sealed class LagHistory
    {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

        public const int Capacity = 2 * 60 * 12;

        private readonly Queue<LagSample> _samples = new();
        private long _lastFrames = -1;
        private long _lastPacketsIn;
        private long _lastPacketsLost;
        private DateTimeOffset _lastTime;

        public IReadOnlyCollection<LagSample> Samples => _samples;

        /// <summary>Adds a sample from counters that only grow; the first after a pause has no rates yet.</summary>
        /// <param name="frames">All frames drawn so far, or null while the World view is not shown.</param>
        public void Add(DateTimeOffset time, long? frames, double? ping, long packetsIn, long packetsLost, float? regionFrames, string region)
        {
            var seconds = (time - _lastTime).TotalSeconds;
            var isNext = seconds > 0 && seconds < 3 * Interval.TotalSeconds;
            var drawn = isNext && _lastFrames >= 0 && frames is { } now && now > _lastFrames ? (float)((now - _lastFrames) / seconds) : float.NaN;
            // The counters begin anew with each region
            var received = packetsIn - _lastPacketsIn;
            var lost = packetsLost - _lastPacketsLost;
            var loss = isNext && received > 0 && lost >= 0 ? (float)(100.0 * lost / (received + lost)) : float.NaN;
            _lastTime = time;
            _lastFrames = frames ?? -1;
            _lastPacketsIn = packetsIn;
            _lastPacketsLost = packetsLost;
            Add(new LagSample(time, drawn, ping is { } milliseconds ? (float)milliseconds : float.NaN, loss, regionFrames ?? float.NaN, region));
        }

        public void Add(LagSample sample)
        {
            while (_samples.Count >= Capacity)
            {
                _samples.Dequeue();
            }

            _samples.Enqueue(sample);
        }

        /// <summary>The worst moment of each measure that went past the lag meter's limit, in words.</summary>
        public static string Describe(IReadOnlyList<LagSample> samples, bool use24Hours)
        {
            var parts = new List<string>();
            for (var measure = 0; measure < LagMeasure.All.Count; measure++)
            {
                var kind = LagMeasure.All[measure];
                var worst = -1;
                for (var index = 0; index < samples.Count; index++)
                {
                    var value = samples[index][measure];
                    if (float.IsNaN(value) || (kind.IsBadAbove ? value <= kind.Limit : value >= kind.Limit))
                    {
                        continue;
                    }

                    if (worst < 0 || (kind.IsBadAbove ? value > samples[worst][measure] : value < samples[worst][measure]))
                    {
                        worst = index;
                    }
                }

                if (worst >= 0)
                {
                    parts.Add($"{kind.Title}: {kind.Text(samples[worst][measure])} at {Clock(samples[worst].Time, use24Hours)}.");
                }
            }

            return samples.Count == 0 ? "Nothing measured yet. A sample is taken every five seconds while you are signed in."
                : parts.Count == 0 ? "Nothing went past what the lag meter calls lag."
                : "The worst: " + string.Join(" ", parts);
        }

        public static string Clock(DateTimeOffset time, bool use24Hours) => time.ToLocalTime().ToString(use24Hours ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.CurrentCulture);

        public static string ToCsv(IEnumerable<LagSample> samples)
        {
            var text = new StringBuilder("time");
            foreach (var measure in LagMeasure.All)
            {
                text.Append(',').Append(measure.Column);
            }

            text.AppendLine(",region");
            foreach (var sample in samples)
            {
                text.Append(sample.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                for (var measure = 0; measure < LagMeasure.All.Count; measure++)
                {
                    text.Append(',');
                    if (float.IsNaN(sample[measure]) == false)
                    {
                        text.Append(sample[measure].ToString("0.##", CultureInfo.InvariantCulture));
                    }
                }

                text.Append(",\"").Append(sample.Region.Replace("\"", "\"\"", StringComparison.Ordinal)).AppendLine("\"");
            }

            return text.ToString();
        }
    }
}

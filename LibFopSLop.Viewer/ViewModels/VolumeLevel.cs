namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The volume and mute of one kind of sound, applied at once (panel_volume_pulldown.xml).</summary>
    public sealed class VolumeLevel(string label, Func<double> read, Action<double> write, Func<bool> readMuted, Action<bool> writeMuted) : ObservableObject
    {
        public string Label { get; } = label;

        public string MuteName { get; } = $"Mute {label}";

        public double Percent
        {
            get => Math.Round(Math.Clamp(read(), 0d, 1d) * 100d);
            set
            {
                var level = Math.Clamp(value, 0d, 100d) / 100d;
                if (Math.Abs(level - read()) < 0.0005)
                {
                    return;
                }

                write(level);
                OnPropertyChanged();
            }
        }

        public bool IsMuted
        {
            get => readMuted();
            set
            {
                if (value == readMuted())
                {
                    return;
                }

                writeMuted(value);
                OnPropertyChanged();
            }
        }

        /// <summary>The setting changed elsewhere.</summary>
        public void Notify()
        {
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(IsMuted));
        }
    }
}

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The official Beacons floater's category toggles (floater_beacons.xml, llfloaterbeacons.cpp).
    /// Categories are scanned once per world tick and rendered as debug beacons while this window
    /// is open; the pipeline's "Highlights" mode is not implemented by this renderer.
    /// </summary>
    public partial class BeaconsWindow : Window
    {
        private readonly MainViewModel? _owner;
        private bool _initializing;

        public BeaconsWindow()
        {
            InitializeComponent();
        }

        public BeaconsWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            var options = owner.BeaconOptions;
            _initializing = true;
            BeaconsCheck.IsChecked = true;
            HighlightsCheck.IsChecked = options.Highlights;
            PhysicalCheck.IsChecked = options.Physical;
            ScriptedCheck.IsChecked = options.Scripted;
            TouchOnlyCheck.IsChecked = options.ScriptedTouch;
            SoundsCheck.IsChecked = options.Sound;
            ParticlesCheck.IsChecked = options.Particles;
            MediaCheck.IsChecked = options.Media;
            WidthSlider.Value = options.WidthPixels;
            WidthValueText.Text = options.WidthPixels.ToString("0");
            SunBeaconCheck.IsChecked = owner.WorldSunBeacon;
            MoonBeaconCheck.IsChecked = owner.WorldMoonBeacon;
            _initializing = false;
            Closed += (_, _) =>
            {
                if (_owner is not null)
                {
                    _owner.SetBeaconOptions(_owner.BeaconOptions with { Enabled = false });
                }
            };
            ApplyOptions();
        }

        private void OnOptionChanged(object? sender, RoutedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            // llfloaterbeacons.cpp keeps Scripted and Touch only mutually exclusive; the clicked
            // checkbox wins.
            if (TouchOnlyCheck.IsChecked == true && ScriptedCheck.IsChecked == true)
            {
                if (ReferenceEquals(sender, TouchOnlyCheck))
                {
                    ScriptedCheck.IsChecked = false;
                }
                else
                {
                    TouchOnlyCheck.IsChecked = false;
                }
            }

            ApplyOptions();
        }

        private void OnWidthChanged(object? sender, RangeBaseValueChangedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            WidthValueText.Text = WidthSlider.Value.ToString("0");
            ApplyOptions();
        }

        private void OnSkyBeaconChanged(object? sender, RoutedEventArgs e)
        {
            if (_initializing || _owner is null)
            {
                return;
            }

            // sunbeacon/moonbeacon persist independently of the floater (llsky.cpp reads the settings
            // every frame), so closing the window does not clear these two markers.
            _owner.WorldSunBeacon = SunBeaconCheck.IsChecked == true;
            _owner.WorldMoonBeacon = MoonBeaconCheck.IsChecked == true;
        }

        private void ApplyOptions()
        {
            var options = new WorldBeaconOptions(
                Enabled: BeaconsCheck.IsChecked == true,
                Physical: PhysicalCheck.IsChecked == true,
                Scripted: ScriptedCheck.IsChecked == true,
                ScriptedTouch: TouchOnlyCheck.IsChecked == true,
                Sound: SoundsCheck.IsChecked == true,
                Particles: ParticlesCheck.IsChecked == true,
                Media: MediaCheck.IsChecked == true,
                WidthPixels: (float)WidthSlider.Value,
                Highlights: HighlightsCheck.IsChecked == true);
            _owner?.SetBeaconOptions(options);
            var categories = 0;
            foreach (var enabled in new[]
            {
                options.Physical,
                options.Scripted,
                options.ScriptedTouch,
                options.Sound,
                options.Particles,
                options.Media,
            })
            {
                if (enabled)
                {
                    categories++;
                }
            }

            StatusText.Show(options.Enabled == false
                ? "Beacons hidden."
                : categories == 0
                    ? "Choose at least one object category."
                    : $"{categories} categor{(categories == 1 ? "y" : "ies")} armed; rescanning observed objects once per second.");
        }
    }
}

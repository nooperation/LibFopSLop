using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Personal lighting (<c>floater_adjust_environment.xml</c>): one slider per sky control, built once from
    /// <see cref="WorldPersonalSky.Fields"/>. Opening captures the current sky; closing keeps the personal sky (as
    /// the official floater does); Reset drops it.
    /// </summary>
    public partial class PersonalLightingWindow : Window
    {
        private readonly MainViewModel? _owner;
        private readonly List<(WorldPersonalSky.Field Field, Slider Slider, TextBlock Value)> _rows = [];
        private bool _loading;

        public PersonalLightingWindow()
        {
            InitializeComponent();
        }

        public PersonalLightingWindow(MainViewModel owner)
            : this()
        {
            _owner = owner;
            foreach (var field in WorldPersonalSky.Fields)
            {
                var value = new TextBlock { Classes = { "muted" }, FontSize = 11, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right };
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                header.Children.Add(new TextBlock { Text = field.Label, FontSize = 12 });
                Grid.SetColumn(value, 1);
                header.Children.Add(value);
                var slider = new Slider
                {
                    Minimum = field.Minimum,
                    Maximum = field.Maximum,
                    SmallChange = 0.01,
                    LargeChange = (field.Maximum - field.Minimum) / 20,
                    Margin = new global::Avalonia.Thickness(0, 0, 0, 4),
                };
                global::Avalonia.Automation.AutomationProperties.SetName(slider, field.Label);
                var row = (field, slider, value);
                slider.PropertyChanged += (_, e) =>
                {
                    if (e.Property == global::Avalonia.Controls.Primitives.RangeBase.ValueProperty)
                    {
                        OnSliderChanged(row);
                    }
                };
                FieldPanel.Children.Add(header);
                FieldPanel.Children.Add(slider);
                _rows.Add(row);
            }

            Opened += (_, _) => Begin();
        }

        private void Begin()
        {
            if (_owner is null)
            {
                return;
            }

            var active = _owner.BeginPersonalLighting();
            FieldPanel.IsEnabled = active;
            ResetButton.IsEnabled = active;
            if (active == false)
            {
                StatusText.Text = "No environment has loaded yet; try again in a moment.";
                return;
            }

            LoadValues();
        }

        private void LoadValues()
        {
            _loading = true;
            try
            {
                foreach (var (field, slider, value) in _rows)
                {
                    var current = _owner?.GetPersonalSkyValue(field.Id) ?? field.Minimum;
                    slider.Value = Math.Clamp(current, field.Minimum, field.Maximum);
                    value.Text = current.ToString("0.00", CultureInfo.InvariantCulture);
                }
            }
            finally
            {
                _loading = false;
            }
        }

        private void OnSliderChanged((WorldPersonalSky.Field Field, Slider Slider, TextBlock Value) row)
        {
            row.Value.Text = row.Slider.Value.ToString("0.00", CultureInfo.InvariantCulture);
            if (_loading == false)
            {
                _owner?.SetPersonalSkyValue(row.Field.Id, (float)row.Slider.Value);
            }
        }

        private void OnResetClick(object? sender, RoutedEventArgs e)
        {
            _owner?.ResetPersonalLighting();
            Close();
        }

        private void OnCloseClick(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}

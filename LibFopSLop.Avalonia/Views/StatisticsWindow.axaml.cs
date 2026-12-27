using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Controls;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Statistics floater (SS1, <c>floater_stats.xml</c>): Basic, Advanced (Render, Texture, Network) and Simulator
    /// (Physics details, Pathfinding, Time, Time details) sections of bars and values. A 0.5 s timer runs only while the
    /// window is open; rows inside collapsed sections are not refreshed, and text changes only when the formatted value
    /// does. The viewport feeds the frame statistics only while this window exists.
    /// </summary>
    public partial class StatisticsWindow : Window
    {
        private static readonly Dictionary<string, bool> s_expanded = new()
        {
            [ViewerStatisticsSampler.Basic] = true,
        };

        private readonly MainViewModel? _owner;
        private readonly Func<WorldViewport?>? _viewport;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly FrameTimeStatistics _frames = new();
        private readonly ViewerStatisticsSampler _sampler = new();
        private readonly List<RowView> _rows = [];
        private WorldViewport? _feeding;
        private long _lastSample;

        public StatisticsWindow()
        {
            InitializeComponent();
        }

        public StatisticsWindow(MainViewModel owner, Func<WorldViewport?> viewport)
            : this()
        {
            _owner = owner;
            _viewport = viewport;
            BuildSections();
            _timer.Tick += (_, _) => Refresh();
            Closed += (_, _) =>
            {
                _timer.Stop();
                if (_feeding is not null && ReferenceEquals(_feeding.FrameStatistics, _frames))
                {
                    _feeding.FrameStatistics = null;
                }
            };
            Refresh();
            _timer.Start();
        }

        /// <summary>Every row's last sampled value, formatted, collapsed sections included (diagnostics).</summary>
        internal IReadOnlyList<(string Section, string Label, string Text)> CurrentValues =>
            _rows.Select(row => (row.Definition.Section, row.Definition.Label, Format(row.Definition, _sampler.Values[row.Index]))).ToArray();

        private void BuildSections()
        {
            var definitions = ViewerStatisticsSampler.Definitions;
            var basic = Section(ViewerStatisticsSampler.Basic, Sections.Children);
            var advanced = Section("Advanced", Sections.Children);
            var render = Section(ViewerStatisticsSampler.Render, advanced.Children.Children, advanced);
            var texture = Section(ViewerStatisticsSampler.Texture, advanced.Children.Children, advanced);
            var network = Section(ViewerStatisticsSampler.Network, advanced.Children.Children, advanced);
            var simulator = Section(ViewerStatisticsSampler.Simulator, Sections.Children);
            // Simulator rows come first, then its nested detail sections, as in the official layout.
            var simulatorRows = new StackPanel { Spacing = 0 };
            simulator.Children.Children.Add(simulatorRows);
            var panels = new Dictionary<string, (StackPanel Panel, Func<bool> Visible)>
            {
                [ViewerStatisticsSampler.Basic] = (basic.Children, basic.Visible),
                [ViewerStatisticsSampler.Render] = (render.Children, render.Visible),
                [ViewerStatisticsSampler.Texture] = (texture.Children, texture.Visible),
                [ViewerStatisticsSampler.Network] = (network.Children, network.Visible),
                [ViewerStatisticsSampler.Simulator] = (simulatorRows, simulator.Visible),
            };
            foreach (var name in new[] { ViewerStatisticsSampler.PhysicsDetails, ViewerStatisticsSampler.Pathfinding, ViewerStatisticsSampler.Time, ViewerStatisticsSampler.TimeDetails })
            {
                var nested = Section(name, simulator.Children.Children, simulator);
                panels[name] = (nested.Children, nested.Visible);
            }

            for (var index = 0; index < definitions.Count; index++)
            {
                var definition = definitions[index];
                var (panel, visible) = panels[definition.Section];
                var label = new TextBlock { Text = definition.Label, TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis };
                var value = new TextBlock { Text = "-", HorizontalAlignment = HorizontalAlignment.Right, Margin = new global::Avalonia.Thickness(8, 0, 0, 0) };
                ToolTip.SetTip(label, definition.Description);
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                grid.Children.Add(label);
                Grid.SetColumn(value, 1);
                grid.Children.Add(value);
                AutomationProperties.SetName(grid, definition.Label);
                AutomationProperties.SetHelpText(grid, definition.Description);
                panel.Children.Add(grid);
                StatBar? bar = null;
                if (definition.BarMax > 0 || definition.ShowHistory)
                {
                    bar = new StatBar { FixedMaximum = definition.BarMax, ShowHistory = definition.ShowHistory, Height = definition.ShowHistory ? 18 : 6 };
                    AutomationProperties.SetAccessibilityView(bar, AccessibilityView.Raw);
                    panel.Children.Add(bar);
                }

                _rows.Add(new RowView(index, definition, grid, value, bar, visible));
            }
        }

        private static (StackPanel Children, Func<bool> Visible) Section(string title, global::Avalonia.Controls.Controls parent, (StackPanel Children, Func<bool> Visible)? owner = null)
        {
            var children = new StackPanel { Spacing = 0 };
            var expander = new Expander
            {
                Header = title,
                Content = children,
                IsExpanded = s_expanded.TryGetValue(title, out var open) && open,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(expander, title);
            expander.Expanded += (_, _) => s_expanded[title] = true;
            expander.Collapsed += (_, _) => s_expanded[title] = false;
            if (parent is { } list)
            {
                list.Add(expander);
            }

            var parentVisible = owner?.Visible;
            return (children, () => expander.IsExpanded && (parentVisible?.Invoke() ?? true));
        }

        private void Refresh()
        {
            if (_owner is null)
            {
                return;
            }

            if (DataUse.Current is { } data)
            {
                DataSessionText.Text = data.Session.ToString();
                DataTodayText.Text = data.Today.ToString();
                var month = data.ThisMonth;
                var limit = _owner.Settings.MonthlyDataLimitGigabytes;
                DataMonthText.Text = limit > 0 ? $"{month} ({DataAmount.Format(month.Total)} of {limit} GB)" : month.ToString();
                if (_owner.SavesData)
                {
                    DataSessionText.Text += ", saving data";
                }
            }

            var viewport = _viewport?.Invoke();
            if (ReferenceEquals(viewport, _feeding) == false)
            {
                if (_feeding is not null && ReferenceEquals(_feeding.FrameStatistics, _frames))
                {
                    _feeding.FrameStatistics = null;
                }

                _feeding = viewport;
                _frames.Reset();
                if (viewport is not null)
                {
                    viewport.FrameStatistics = _frames;
                }
            }

            var now = Stopwatch.GetTimestamp();
            var elapsed = _lastSample == 0 ? 0 : Stopwatch.GetElapsedTime(_lastSample, now).TotalSeconds;
            _lastSample = now;
            var inputs = _owner.ReadStatisticsInputs(viewport, _frames, elapsed);
            _sampler.Sample(inputs);
            var values = _sampler.Values;
            foreach (var row in _rows)
            {
                var value = values[row.Index];
                if (value is { } number)
                {
                    row.Bar?.Push(number);
                }

                if (row.Visible() == false)
                {
                    continue;
                }

                var text = Format(row.Definition, value);
                if (row.Value.Text != text)
                {
                    row.Value.Text = text;
                    AutomationProperties.SetName(row.Grid, row.Definition.Label + ": " + text);
                }
            }
        }

        internal static string Format(StatisticDefinition definition, double? value)
        {
            if (value is not { } number || double.IsFinite(number) == false)
            {
                return "-";
            }

            var text = number.ToString("N" + definition.Decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);
            return definition.Unit.Length == 0 ? text : text + " " + definition.Unit;
        }

        private sealed record RowView(int Index, StatisticDefinition Definition, Grid Grid, TextBlock Value, StatBar? Bar, Func<bool> Visible);
    }
}

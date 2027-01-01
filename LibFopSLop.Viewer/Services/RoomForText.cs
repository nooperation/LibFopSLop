using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Columns, rows, boxes and buttons with a fixed size were measured for text of the usual size. With larger text they grow in
    /// the same proportion, or words would be cut off or lie over each other.
    /// </summary>
    public static class RoomForText
    {
        /// <summary>The sizes as they are in the window's file, and the text size they were last fitted to.</summary>
        private sealed record Measured(double[] Columns, double[] Rows, double Width, double Height, double MaxWidth, double MaxHeight)
        {
            public double Text { get; set; } = 1;
        }

        private static readonly AttachedProperty<Measured?> s_measured = AvaloniaProperty.RegisterAttached<Control, Measured?>("Measured", typeof(RoomForText));
        private static bool s_isStarted;

        /// <summary>From now on for every control that is shown, also in menus and in rows that are made later.</summary>
        public static void Start()
        {
            if (s_isStarted == false)
            {
                s_isStarted = true;
                Control.LoadedEvent.AddClassHandler<Control>(static (control, _) => Fit(control, TextSizes.Applied), RoutingStrategies.Direct);
            }
        }

        /// <summary>After another text size was chosen, for what is shown already.</summary>
        public static void FitAll(Visual root)
        {
            ArgumentNullException.ThrowIfNull(root);
            foreach (var control in root.GetVisualDescendants().OfType<Control>())
            {
                Fit(control, TextSizes.Applied);
            }
        }

        /// <summary>Before a window is shown: one that takes its size from its content would keep that of the small content.</summary>
        public static void FitUnshown(Control root)
        {
            ArgumentNullException.ThrowIfNull(root);
            foreach (var control in root.GetLogicalDescendants().OfType<Control>())
            {
                Fit(control, TextSizes.Applied);
            }
        }

        public static void Fit(Control control, double text)
        {
            ArgumentNullException.ThrowIfNull(control);
            var measured = control.GetValue(s_measured);
            if (text == (measured?.Text ?? 1) || HasText(control) == false)
            {
                return;
            }

            if (measured is null)
            {
                measured = Measure(control);
                control.SetValue(s_measured, measured);
            }

            measured.Text = text;
            if (control is Grid grid)
            {
                for (var index = 0; index < measured.Columns.Length && index < grid.ColumnDefinitions.Count; index++)
                {
                    if (measured.Columns[index] > 0)
                    {
                        grid.ColumnDefinitions[index].Width = new GridLength(Math.Round(measured.Columns[index] * text));
                    }
                }

                for (var index = 0; index < measured.Rows.Length && index < grid.RowDefinitions.Count; index++)
                {
                    if (measured.Rows[index] > 0)
                    {
                        grid.RowDefinitions[index].Height = new GridLength(Math.Round(measured.Rows[index] * text));
                    }
                }
            }

            Set(Layoutable.WidthProperty, measured.Width);
            Set(Layoutable.HeightProperty, measured.Height);
            Set(Layoutable.MaxWidthProperty, measured.MaxWidth);
            Set(Layoutable.MaxHeightProperty, measured.MaxHeight);

            void Set(StyledProperty<double> property, double usual)
            {
                if (double.IsFinite(usual))
                {
                    control.SetCurrentValue(property, Math.Round(usual * text));
                }
            }
        }

        /// <summary>
        /// Pictures and colour fields keep their size, and so do columns the user moves. What is inside a control is the theme's:
        /// a slider fell over when the grid in it changed.
        /// </summary>
        private static bool HasText(Control control) => control.TemplatedParent is null && control switch
        {
            Grid grid => grid.Children.Any(static child => child is GridSplitter) == false,
            Button or TextBox or TextBlock or ComboBox or NumericUpDown or CheckBox or ListBox or AutoCompleteBox => true,
            StackPanel or DockPanel or ScrollViewer => true,
            Controls.FrameStageGraph or Controls.DayCycleTimeline => true,
            Border border => border.IsSet(Layoutable.WidthProperty) == false || border.IsSet(Layoutable.HeightProperty) == false,
            _ => false,
        };

        private static Measured Measure(Control control) => new(
            control is Grid columns ? [.. columns.ColumnDefinitions.Select(static column => column.Width.IsAbsolute ? column.Width.Value : 0)] : [],
            control is Grid rows ? [.. rows.RowDefinitions.Select(static row => row.Height.IsAbsolute ? row.Height.Value : 0)] : [],
            Own(control, Layoutable.WidthProperty),
            Own(control, Layoutable.HeightProperty),
            Own(control, Layoutable.MaxWidthProperty),
            Own(control, Layoutable.MaxHeightProperty));

        private static double Own(Control control, StyledProperty<double> property) => control.IsSet(property) ? control.GetValue(property) : double.NaN;
    }
}

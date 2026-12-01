using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    public partial class AttachWindow : Window
    {
        private sealed record PointOption(AttachmentPoint Point, string Label)
        {
            public override string ToString() => Label;
        }

        public AttachWindow()
        {
            InitializeComponent();
        }

        public AttachWindow(string itemName)
            : this()
        {
            ItemText.Text = $"Choose where to attach {itemName}.";
            var options = Enum.GetValues<AttachmentPoint>()
                .Select(point => new PointOption(point, SplitWords(point.ToString())))
                .ToArray();
            PointBox.ItemsSource = options;
            PointBox.SelectedItem = options.First(option => option.Point == AttachmentPoint.Chest);
        }

        private void OnAttachClick(object? sender, RoutedEventArgs e)
        {
            if (PointBox.SelectedItem is PointOption option)
            {
                Close(option.Point);
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(null);
        }

        private static string SplitWords(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length + 8);
            for (var index = 0; index < value.Length; index++)
            {
                if (index > 0 && char.IsUpper(value[index]) && !char.IsUpper(value[index - 1]))
                {
                    builder.Append(' ');
                }

                builder.Append(value[index]);
            }

            return builder.ToString();
        }
    }
}

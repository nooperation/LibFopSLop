using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.Controls;

namespace LibFopSLop.Phone;

/// <summary>The world over the whole screen, and in words why there is none when it cannot be drawn.</summary>
internal sealed class PhoneScreen : Panel
{
    public PhoneScreen(WorldView world)
    {
        Background = new SolidColorBrush(Color.Parse("#1F2933"));
        Children.Add(world);
        var failure = new TextBlock
        {
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(24),
        };
        failure.Bind(IsVisibleProperty, new Binding(nameof(WorldView.HasInitializationError)) { Source = world });
        failure.Bind(TextBlock.TextProperty, new Binding(nameof(WorldView.FailureDetail)) { Source = world });
        Children.Add(failure);
    }
}

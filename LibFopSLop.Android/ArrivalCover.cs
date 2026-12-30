using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Phone;

/// <summary>
/// Over the world while a region comes in: until then nothing is drawn but the sky (MainViewModel.BeginWorldSettling).
/// The buttons stay above it, so that chat and the menu need not wait.
/// </summary>
internal sealed class ArrivalCover : Border
{
    public ArrivalCover(MainViewModel viewModel)
    {
        DataContext = viewModel;
        Background = PhoneStyle.Page;
        this.Bind(IsVisibleProperty, new Binding(nameof(MainViewModel.IsWorldSettling)));
        var text = PhoneStyle.Text(size: 18, isBold: true);
        text.TextAlignment = TextAlignment.Center;
        text.Bind(TextBlock.TextProperty, new Binding(nameof(MainViewModel.WorldSettlingText)));
        var content = new StackPanel { Spacing = 20, Margin = new Thickness(32), MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(text);
        var bar = PhoneStyle.WorkingBar(viewModel, nameof(MainViewModel.IsWorldSettling));
        AutomationProperties.SetName(bar, "Loading");
        content.Children.Add(bar);
        var show = PhoneStyle.Button("Show it now", viewModel.EndWorldSettling);
        show.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(show);
        Child = content;
    }
}

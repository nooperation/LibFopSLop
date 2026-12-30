using Avalonia;
using Avalonia.Controls;

namespace LibFopSLop.Phone;

/// <summary>
/// The words of a chat bubble with the time at their lower right. The time stands on the last line of the words where that
/// line leaves room, as chat apps have it; a line of its own under every short answer took half the screen.
/// </summary>
internal sealed class FootedText : Panel
{
    private const double Gap = 12;

    private readonly TextBlock _words;
    private readonly Control _foot;

    public FootedText(TextBlock words, Control foot)
    {
        _words = words;
        _foot = foot;
        Children.Add(words);
        Children.Add(foot);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _foot.Measure(Size.Infinity);
        _words.Measure(availableSize);
        var words = _words.DesiredSize;
        var foot = _foot.DesiredSize;
        var lines = _words.TextLayout.TextLines;
        var lastLine = lines.Count > 0 ? lines[^1].WidthIncludingTrailingWhitespace : 0;
        if (lastLine + Gap + foot.Width <= availableSize.Width)
        {
            return new Size(Math.Max(words.Width, lastLine + Gap + foot.Width), Math.Max(words.Height, foot.Height));
        }

        return new Size(Math.Max(words.Width, foot.Width), words.Height + foot.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _words.Arrange(new Rect(0, 0, finalSize.Width, _words.DesiredSize.Height));
        var foot = _foot.DesiredSize;
        _foot.Arrange(new Rect(finalSize.Width - foot.Width, finalSize.Height - foot.Height, foot.Width, foot.Height));
        return finalSize;
    }
}

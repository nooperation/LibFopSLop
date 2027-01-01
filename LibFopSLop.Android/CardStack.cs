using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Phone;

/// <summary>A question or a menu, on a sheet that comes up from the lower edge, where the thumb is.</summary>
/// <param name="Key">What it is about, to take it away again; two of the same key replace each other.</param>
/// <param name="Dismissed">When it is left without a choice.</param>
internal sealed record PhoneCard(object Key, string Title, string Text, IReadOnlyList<CardChoice> Choices, Action? Dismissed = null, Control? Extra = null)
{
    /// <summary>The user opened it: it goes when something else is tapped. A question stays until it is answered.</summary>
    public bool IsMenu { get; init; }

    /// <summary>A question that follows from what the user does just now: it goes before what waits.</summary>
    public bool GoesFirst { get; init; }

    /// <summary>Left without an answer it is kept aside, to be answered later.</summary>
    public bool CanWait { get; init; }

    /// <summary>Where to type at once. Only for what the user asked for: else it would catch what is being typed elsewhere.</summary>
    public TextBox? TypeInto { get; init; }

    /// <summary>Side by side over the choices, for what is used most.</summary>
    public IReadOnlyList<CardChoice> Tiles { get; init; } = [];

    /// <summary>The buttons of a script, three to a row and the first ones lowest, as scripts count on (lltoastnotifypanel.cpp).</summary>
    public IReadOnlyList<CardChoice> Buttons { get; init; } = [];
}

/// <param name="Pressed">Returns false to leave the card where it is.</param>
internal sealed record CardChoice(string Label, Func<bool> Pressed, bool IsMain = false)
{
    public CardChoice(string label, Action pressed, bool isMain = false)
        : this(label, () => { pressed(); return true; }, isMain)
    {
    }

    public Geometry? Icon { get; init; }

    /// <summary>Cannot be taken back easily.</summary>
    public bool IsGrave { get; init; }

    /// <summary>
    /// The app's own way out of a script's question: a row with a picture under a line, which no button of the script can
    /// look like, whatever the script calls it.
    /// </summary>
    public bool IsApart { get; init; }
}

/// <summary>Shows cards one after the other, in the order they came; a menu the user opens goes before what waits.</summary>
internal sealed class CardStack : Panel
{
    private const int TilesInRow = 4;
    private const int ButtonsInRow = 3;
    private const int LongestInPair = 14;
    private const double WidestSheet = 480;
    private const double SwipeAway = 70;
    // A question can come up under a finger that was meant for something else
    private static readonly TimeSpan s_deafTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan s_slide = TimeSpan.FromMilliseconds(180);

    private readonly List<PhoneCard> _cards = [];
    private readonly List<PhoneCard> _aside = [];
    private readonly HashSet<object> _startAside = [];
    private PhoneCard? _shown;
    private Border? _sheet;
    private long _shownAt;

    public CardStack()
    {
        IsVisible = false;
        Background = PhoneStyle.Shade;
        PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, this) && _shown is { IsMenu: true })
            {
                e.Handled = true;
                Dismiss();
            }
        };
        KeyDown += (_, e) =>
        {
            // The key at the corner of the keyboard
            if (e.Key == Key.Enter && e.Source is TextBox { AcceptsReturn: false } && _shown is { } card && card.Choices.FirstOrDefault(static choice => choice.IsMain) is { } main)
            {
                e.Handled = true;
                Choose(card, main);
            }
        };
    }

    /// <summary>A choice was made; what the viewer says next is about it.</summary>
    public event Action? Chosen;

    /// <summary>What was put aside is more or less now.</summary>
    public event Action? AsideChanged;

    /// <summary>The questions that were put aside, the oldest first.</summary>
    public IReadOnlyList<string> Aside => [.. _aside.Select(static card => card.Title)];

    /// <summary>What the offers that still wait for an answer are about, and whether each was put aside.</summary>
    public IReadOnlyList<(object Key, bool IsAside)> Offers =>
        [.. _cards.Where(static card => card.CanWait).Select(static card => (card.Key, false)), .. _aside.Select(static card => (card.Key, true))];

    /// <summary>These were put aside on the screen before this one; shown here they go there at once.</summary>
    public void StartAside(IEnumerable<object> keys) => _startAside.UnionWith(keys);

    /// <summary>What the system's bars and the keyboard cover; the shade goes under them, what is read does not.</summary>
    public Thickness Covered
    {
        get;
        set
        {
            field = value;
            Place();
        }
    }

    public bool HasCard => _shown is not null;

    /// <summary>Whether what can wait has to: the user does not want to be disturbed.</summary>
    public Func<bool>? HoldsBack { get; init; }

    public void Show(PhoneCard card)
    {
        _cards.RemoveAll(other => Equals(other.Key, card.Key));
        TakeFromAside(other => Equals(other.Key, card.Key));
        if (card.CanWait && (HoldsBack?.Invoke() == true || _startAside.Contains(card.Key)))
        {
            _aside.Add(card);
            AsideChanged?.Invoke();
        }
        else if (card.IsMenu || card.GoesFirst)
        {
            _cards.Insert(0, card);
        }
        else
        {
            _cards.Add(card);
        }

        Refresh();
    }

    /// <summary>Takes a card away that needs no answer any more.</summary>
    public void Remove(object key)
    {
        _cards.RemoveAll(card => Equals(card.Key, key));
        TakeFromAside(card => Equals(card.Key, key));
        Refresh();
    }

    public void ShowAside()
    {
        _cards.AddRange(_aside);
        TakeFromAside(static _ => true);
        Refresh();
    }

    /// <summary>Signed out: nobody can answer them any more.</summary>
    public void ForgetOffers()
    {
        _cards.RemoveAll(static card => card.CanWait);
        TakeFromAside(static _ => true);
        Refresh();
    }

    private void TakeFromAside(Predicate<PhoneCard> taken)
    {
        if (_aside.RemoveAll(taken) > 0)
        {
            AsideChanged?.Invoke();
        }
    }

    public void Dismiss()
    {
        if (_shown is { } card)
        {
            _cards.Remove(card);
            Refresh();
            card.Dismissed?.Invoke();
            if (card.CanWait)
            {
                _aside.Add(card);
                AsideChanged?.Invoke();
            }
        }
    }

    private void Choose(PhoneCard card, CardChoice choice)
    {
        if (ReferenceEquals(card, _shown) == false || (card.IsMenu == false && Stopwatch.GetElapsedTime(_shownAt) < s_deafTime))
        {
            return;
        }

        Chosen?.Invoke();
        if (choice.Pressed())
        {
            _cards.Remove(card);
            Refresh();
        }
    }

    private void Refresh()
    {
        var next = _cards.Count > 0 ? _cards[0] : null;
        if (ReferenceEquals(next, _shown))
        {
            return;
        }

        Children.Clear();
        PhoneStyle.ForgetGone(this);
        _sheet = null;
        var isNextStep = next is not null && _shown is { } before && Equals(before.Key, next.Key);
        _shown = next;
        IsVisible = next is not null;
        if (next is null)
        {
            return;
        }

        _shownAt = Stopwatch.GetTimestamp();
        DiagnosticsHub.Record("phone-card", next.Title, new { choices = next.Tiles.Concat(next.Buttons).Concat(next.Choices).Select(static choice => choice.Label).ToArray(), waiting = _cards.Count - 1 });
        _sheet = new Border
        {
            Background = PhoneStyle.Card,
            CornerRadius = new CornerRadius(20, 20, 0, 0),
            MaxWidth = WidestSheet,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = ContentOf(next),
        };
        Place();
        Children.Add(_sheet);
        if (isNextStep == false)
        {
            SlideIn(_sheet);
        }

        if (next.TypeInto is { } box)
        {
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Loaded);
        }
    }

    private Control ContentOf(PhoneCard card)
    {
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var head = new StackPanel { Spacing = 8, Margin = new Thickness(20, card.IsMenu ? 4 : 20, 20, 12) };
        var title = PhoneStyle.Text(card.Title, size: 18, isBold: true);
        AutomationProperties.SetHeadingLevel(title, 1);
        head.Children.Add(title);
        if (card.Text.Length > 0)
        {
            head.Children.Add(PhoneStyle.Text(card.Text, card.IsMenu ? PhoneStyle.Quiet : null, card.IsMenu ? 14 : 16));
        }

        if (card.Extra is { } extra)
        {
            // Shown before, until a menu came in front of it: it is still in the sheet of that time
            (extra.Parent as Panel)?.Children.Remove(extra);
            head.Children.Add(extra);
        }

        list.Children.Add(head);
        if (card.Tiles.Count > 0)
        {
            var tiles = new UniformGrid { Columns = TilesInRow, Margin = new Thickness(8, 0, 8, 8) };
            foreach (var tile in card.Tiles)
            {
                tiles.Children.Add(TileOf(card, tile));
            }

            list.Children.Add(tiles);
        }

        if (card.Buttons.Count > 0)
        {
            list.Children.Add(GridOf(card));
        }

        var choices = card.Choices;
        if (card.CanWait && choices is [var yes, var no, ..] && yes.Label.Length <= LongestInPair && no.Label.Length <= LongestInPair)
        {
            // The two real answers side by side; the sheet stays low
            var pair = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*"), Margin = new Thickness(20, 4) };
            pair.Children.Add(PhoneStyle.Button(yes.Label, () => Choose(card, yes), yes.IsMain));
            var second = PhoneStyle.Button(no.Label, () => Choose(card, no), no.IsMain);
            Grid.SetColumn(second, 2);
            pair.Children.Add(second);
            list.Children.Add(pair);
            choices = [.. choices.Skip(2)];
        }

        var hasLine = false;
        foreach (var choice in choices)
        {
            if (choice.IsApart)
            {
                if (hasLine == false)
                {
                    hasLine = true;
                    list.Children.Add(new Border { Height = 1, Background = PhoneStyle.Raised, Margin = new Thickness(20, 8, 20, 4) });
                }

                var row = PhoneStyle.Row(choice.Icon, choice.Label, string.Empty, () => Choose(card, choice), brush: choice.IsGrave ? PhoneStyle.Trouble : null).InTwoLines();
                row.Padding = new Thickness(20, 6);
                list.Children.Add(row);
                continue;
            }

            if (card.IsMenu)
            {
                // A choice may be a place or a thing with a long name; what is chosen must be readable to its end
                list.Children.Add(PhoneStyle.Row(choice.Icon, choice.Label, string.Empty, () => Choose(card, choice), brush: choice.IsGrave ? PhoneStyle.Trouble : null).InTwoLines());
                continue;
            }

            var button = PhoneStyle.Button(choice.Label, () => Choose(card, choice), choice.IsMain);
            button.Margin = new Thickness(20, 4);
            if (choice.IsGrave)
            {
                button.Foreground = PhoneStyle.Trouble;
            }

            list.Children.Add(button);
        }

        var scroller = new PageScroller { Content = list };
        if (card.IsMenu == false)
        {
            return scroller;
        }

        var content = new DockPanel();
        var handle = HandleOf();
        DockPanel.SetDock(handle, Dock.Top);
        content.Children.Add(handle);
        content.Children.Add(scroller);
        return content;
    }

    private Control GridOf(PhoneCard card)
    {
        // One or two fill the row: a lone "OK" a third wide looked like a part was missing
        var inRow = Math.Min(ButtonsInRow, card.Buttons.Count);
        var grid = new UniformGrid { Columns = inRow, Margin = new Thickness(16, 0, 16, 8) };
        var rows = (card.Buttons.Count + inRow - 1) / inRow;
        for (var row = rows - 1; row >= 0; row--)
        {
            for (var column = 0; column < inRow; column++)
            {
                var index = (row * inRow) + column;
                if (index >= card.Buttons.Count)
                {
                    grid.Children.Add(new Panel());
                    continue;
                }

                var choice = card.Buttons[index];
                var button = PhoneStyle.Button(choice.Label, () => Choose(card, choice));
                button.Margin = new Thickness(4);
                button.Padding = new Thickness(4);
                button.VerticalAlignment = VerticalAlignment.Stretch;
                grid.Children.Add(button);
            }
        }

        return grid;
    }

    private Button TileOf(PhoneCard card, CardChoice choice)
    {
        var label = PhoneStyle.Text(choice.Label, size: 13);
        label.TextAlignment = TextAlignment.Center;
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(new Border
        {
            Width = PhoneStyle.WorldButton,
            Height = PhoneStyle.WorldButton,
            CornerRadius = new CornerRadius(PhoneStyle.WorldButton / 2),
            Background = PhoneStyle.Raised,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = choice.Icon is { } icon ? PhoneIcons.Draw(icon) : null,
        });
        content.Children.Add(label);
        var tile = new Button
        {
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = default,
            Padding = new Thickness(2, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(tile, choice.Label);
        tile.Click += (_, _) => Choose(card, choice);
        return tile;
    }

    /// <summary>The bar at the top of a menu: it can be drawn down with it.</summary>
    private Control HandleOf()
    {
        var handle = new Border
        {
            Background = Brushes.Transparent,
            Height = 28,
            Child = new Border { Width = 36, Height = 4, CornerRadius = new CornerRadius(2), Background = PhoneStyle.Quiet, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        double? from = null;
        handle.PointerPressed += (_, e) =>
        {
            from = e.GetPosition(this).Y;
            e.Pointer.Capture(handle);
        };
        handle.PointerMoved += (_, e) =>
        {
            if (from is { } start && _sheet is { } sheet)
            {
                sheet.Transitions = null;
                sheet.RenderTransform = ShiftedBy(Math.Max(0, e.GetPosition(this).Y - start));
            }
        };
        handle.PointerReleased += (_, e) =>
        {
            var way = from is { } start ? e.GetPosition(this).Y - start : 0;
            from = null;
            if (way > SwipeAway)
            {
                Dismiss();
            }
            else if (_sheet is { } sheet)
            {
                sheet.RenderTransform = ShiftedBy(0);
            }
        };
        return handle;
    }

    private void Place()
    {
        if (_sheet is not { } sheet)
        {
            return;
        }

        sheet.Margin = new Thickness(Covered.Left, Covered.Top + 24, Covered.Right, 0);
        // Its colour goes on behind the bar below
        sheet.Padding = new Thickness(0, 0, 0, Covered.Bottom);
    }

    private static void SlideIn(Border sheet)
    {
        if (Android.Animation.ValueAnimator.AreAnimatorsEnabled() == false)
        {
            // Switched off for the whole phone
            return;
        }

        sheet.RenderTransform = ShiftedBy(160);
        sheet.Opacity = 0;
        Dispatcher.UIThread.Post(() =>
        {
            sheet.Transitions =
            [
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = s_slide, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = OpacityProperty, Duration = s_slide },
            ];
            sheet.RenderTransform = ShiftedBy(0);
            sheet.Opacity = 1;
        }, DispatcherPriority.Loaded);
    }

    private static TransformOperations ShiftedBy(double down)
    {
        var shift = TransformOperations.CreateBuilder(1);
        shift.AppendTranslate(0, down);
        return shift.Build();
    }
}

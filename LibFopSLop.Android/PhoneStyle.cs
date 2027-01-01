using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace LibFopSLop.Phone;

/// <summary>
/// The colours of the pages, light or dark. <see cref="Own"/> is the ground of what is one's own or chosen, and carries the
/// same writing as a page does.
/// </summary>
internal sealed record PhoneLook(bool IsLight, IBrush Page, IBrush Card, IBrush Raised, IBrush Ink, IBrush Quiet, IBrush Name, IBrush Trouble, IBrush Own);

/// <summary>The few looks the phone's screens are made of. Everything to be touched is at least 48 high and wide.</summary>
internal static class PhoneStyle
{
    public const double TouchHeight = 48;
    private const string RowClass = "row";

    /// <summary>The buttons over the world, which are pressed without looking.</summary>
    public const double WorldButton = 56;

    /// <summary>The dark look. What lies over the 3D world is always drawn with it: the world is not a page.</summary>
    public static readonly PhoneLook Dark = new(false, Solid("#1F2933"), Solid("#2B3743"), Solid("#3A4855"), Brushes.White,
        Solid("#B6C2CD"), Solid("#8CC8FF"), Solid("#FFB4A8"), Solid("#1F5F8B"));

    /// <summary>The light look. Each writing colour stands out from each ground by 5 to 1 or more.</summary>
    public static readonly PhoneLook Light = new(true, Solid("#F4F6F8"), Solid("#FFFFFF"), Solid("#E4E9EE"), Solid("#17202A"),
        Solid("#52606D"), Solid("#1F5F8B"), Solid("#B3261E"), Solid("#D2E7F8"));

    /// <summary>The look in use. Set before a screen is made: what is made keeps the colours it was made with.</summary>
    public static PhoneLook Look { get; set; } = Dark;

    public static IBrush Page => Look.Page;

    public static IBrush Card => Look.Card;

    public static IBrush Raised => Look.Raised;

    /// <summary>What is written and drawn, where nothing else is said.</summary>
    public static IBrush Ink => Look.Ink;

    public static IBrush Quiet => Look.Quiet;

    public static IBrush Name => Look.Name;

    public static IBrush Trouble => Look.Trouble;

    public static IBrush Own => Look.Own;

    /// <summary>The app's blue as a ground, in both looks. What stands on it is <see cref="OnAccent"/>.</summary>
    public static readonly IBrush Accent = Solid("#1F5F8B");
    public static readonly IBrush OnAccent = Brushes.White;
    public static readonly IBrush OverWorld = Solid("#B31F2933");
    public static readonly IBrush Strip = Solid("#E62B3743");
    public static readonly IBrush Shade = Solid("#99000000");
    public static readonly IBrush Badge = Solid("#C62828");
    /// <summary>The microphone is open. White on it can be read, and it is not the blue that stands for "chosen".</summary>
    public static readonly IBrush Talking = Solid("#1E7B3C");

    private static ImmutableSolidColorBrush Solid(string colour) => new(Color.Parse(colour));

    /// <summary>What can be read on a ground of any colour: white on the darker ones, the quiet colour of the light look on the others.</summary>
    public static IBrush On(IBrush ground)
    {
        if (ground is not ISolidColorBrush { Color: var colour })
        {
            return OnAccent;
        }

        // Rec. 709 weights on the stored values: near enough to tell a pale ground from a strong one
        var light = ((0.2126 * colour.R) + (0.7152 * colour.G) + (0.0722 * colour.B)) / 255;
        return light > 0.7 ? Light.Quiet : OnAccent;
    }

    /// <summary>
    /// To be called after something was taken out of <paramref name="parent"/>. Once anything has asked what is on the
    /// screen (TalkBack, a helper app, a test), every control has an automation peer, and a peer keeps the list of its
    /// children until it is asked for it again: what was taken off the screen stays in memory with all it holds. For the
    /// 3D world that was 300 MB. Asking for the list makes it anew; without a peer there is nothing to do.
    /// </summary>
    public static void ForgetGone(Control? parent)
    {
        if (parent is not null && ControlAutomationPeer.FromElement(parent) is { } peer)
        {
            _ = peer.GetChildren();
        }
    }

    /// <summary>How large the user wants text on the whole phone.</summary>
    public static double TextScale { get; set => field = Math.Clamp(value, 0.85, 1.6); } = 1;

    public static double Size(double size) => size * TextScale;

    public static TextBlock Text(string text = "", IBrush? brush = null, double size = 16, bool isBold = false) => new()
    {
        Text = text,
        Foreground = brush ?? Ink,
        FontSize = Size(size),
        FontWeight = isBold ? FontWeight.SemiBold : FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>One line, cut off where it does not fit.</summary>
    public static TextBlock Line(string text = "", IBrush? brush = null, double size = 16, bool isBold = false)
    {
        var line = Text(text, brush, size, isBold);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        return line;
    }

    /// <summary>The heading of a group of rows.</summary>
    public static TextBlock Heading(string text)
    {
        var heading = Text(text, Name, 14, isBold: true);
        heading.Margin = new Thickness(16, 16, 16, 4);
        AutomationProperties.SetHeadingLevel(heading, 2);
        return heading;
    }

    public static Button Button(string text, Action pressed, bool isMain = false)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
            MinHeight = TouchHeight,
            MinWidth = TouchHeight,
            FontSize = Size(16),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (isMain)
        {
            button.Classes.Add("accent");
        }

        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => pressed();
        return button;
    }

    /// <summary>A picture to tap, without a frame; its name is for those who hear it.</summary>
    public static Button IconButton(Geometry icon, string name, Action pressed, IBrush? brush = null)
    {
        var button = new Button
        {
            Content = PhoneIcons.Draw(icon, brush: brush),
            Width = TouchHeight,
            Height = TouchHeight,
            Padding = default,
            Background = Brushes.Transparent,
            BorderThickness = default,
            CornerRadius = new CornerRadius(TouchHeight / 2),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => pressed();
        return button;
    }

    public static TextBox Box(string label)
    {
        var box = new TextBox { PlaceholderText = label, MinHeight = TouchHeight, FontSize = Size(16), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, label);
        return box;
    }

    /// <summary>
    /// A bar that runs while the property is true. Hidden is not enough: an invisible one goes on moving, and with it the main
    /// thread sixty times a second, also while the app is in the background.
    /// </summary>
    public static ProgressBar WorkingBar(object source, string property)
    {
        var bar = new ProgressBar();
        bar.Bind(Visual.IsVisibleProperty, new Binding(property) { Source = source });
        bar.Bind(ProgressBar.IsIndeterminateProperty, new Binding(property) { Source = source });
        return bar;
    }

    /// <summary>A box to search with: its key on the keyboard says so, and a cross empties it.</summary>
    public static TextBox SearchBox(string label)
    {
        var box = Box(label);
        TextInputOptions.SetReturnKeyType(box, TextInputReturnKeyType.Search);
        TextInputOptions.SetShowSuggestions(box, false);
        var clear = IconButton(PhoneIcons.Close, "Clear the search", () =>
        {
            box.Text = string.Empty;
            box.Focus();
        });
        clear.Focusable = false;
        clear.IsVisible = false;
        box.InnerRightContent = clear;
        box.TextChanged += (_, _) => clear.IsVisible = string.IsNullOrEmpty(box.Text) == false;
        return box;
    }

    /// <summary>The box stands beside the first line, so the room around it is a margin.</summary>
    public static CheckBox Check(string text) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, FontSize = Size(16), Margin = new Thickness(0, 8) };

    /// <summary>A row of a list: a picture, what it is, and what there is to say about it.</summary>
    public static Button Row(Geometry? icon, string title, string detail, Action pressed, Control? end = null, IBrush? brush = null)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Line(title, brush));
        if (detail.Length > 0)
        {
            // What a row is for must not be cut off where the screen is narrow or the text is set large
            var about = Text(detail, Quiet, 14);
            about.MaxLines = TextScale >= 1.3 ? 3 : 2;
            about.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(about);
        }

        var content = new DockPanel { HorizontalSpacing = 16 };
        if (icon is not null)
        {
            var picture = PhoneIcons.Draw(icon, brush: brush ?? Quiet);
            DockPanel.SetDock(picture, Dock.Left);
            content.Children.Add(picture);
        }

        if (end is not null)
        {
            DockPanel.SetDock(end, Dock.Right);
            content.Children.Add(end);
        }

        content.Children.Add(texts);
        var row = new Button
        {
            Content = content,
            MinHeight = detail.Length > 0 ? 64 : 52,
            Padding = new Thickness(16, 6),
            Background = Brushes.Transparent,
            BorderThickness = default,
            CornerRadius = default,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        row.Classes.Add(RowClass);
        AutomationProperties.SetName(row, detail.Length > 0 ? $"{title}, {detail}" : title);
        row.Click += (_, _) => pressed();
        return row;
    }

    /// <summary>A row that cannot be tapped steps back; the theme's grey field made it stand out instead.</summary>
    public static Styles RestingRows() =>
    [
        new Style(static row => row.OfType<Button>().Class(RowClass).Class(":disabled"))
        {
            Setters = { new Setter(Visual.OpacityProperty, 0.55) },
        },
        new Style(static row => row.OfType<Button>().Class(RowClass).Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
        },
    ];

    /// <summary>The second line of a row made with something to say about it, for what changes while the row stays.</summary>
    public static TextBlock? AboutOf(this Button row) =>
        row.Content is DockPanel content ? content.Children.OfType<StackPanel>().LastOrDefault()?.Children.ElementAtOrDefault(1) as TextBlock : null;

    /// <summary>For a second line that is a glimpse of something longer, such as the last message of a chat.</summary>
    public static Button OnOneLine(this Button row)
    {
        if (row.AboutOf() is { } about)
        {
            about.TextWrapping = TextWrapping.NoWrap;
            about.MaxLines = 1;
        }

        return row;
    }

    /// <summary>For lists of long names that begin alike, where the end tells them apart.</summary>
    public static Button InTwoLines(this Button row)
    {
        if (row.Content is DockPanel content && content.Children.OfType<StackPanel>().LastOrDefault()?.Children.FirstOrDefault() is TextBlock title)
        {
            title.TextWrapping = TextWrapping.Wrap;
            title.MaxLines = 2;
        }

        return row;
    }

    /// <summary>Shows how something stands; the row around it is what is tapped.</summary>
    public static ToggleSwitch Switch(bool isOn) => new RowSwitch
    {
        IsChecked = isOn,
        OnContent = null,
        OffContent = null,
        MinWidth = 0,
        Width = 44,
        HorizontalAlignment = HorizontalAlignment.Right,
        IsHitTestVisible = false,
        Focusable = false,
    };

    /// <summary>A row with a switch: all of it is tapped. The second part brings it up to date after a change from elsewhere.</summary>
    public static (Button Row, Action Update) SwitchRow(string title, string detail, Func<bool> read, Action<bool> set)
    {
        var shown = Switch(read());
        Button? row = null;
        row = Row(null, title, detail, () =>
        {
            set(read() == false);
            Update();
        }, shown);
        Update();
        return (row, Update);

        void Update()
        {
            shown.IsChecked = read();
            AutomationProperties.SetName(row!, $"{title}, {(read() ? "on" : "off")}{(detail.Length > 0 ? $", {detail}" : string.Empty)}");
        }
    }

    /// <summary>A round button over the world. It can be seen through, and holding it is told apart from tapping it.</summary>
    public static Button RoundButton(Geometry icon, string name, Action? pressed = null, Action<bool>? held = null)
    {
        var button = IconButton(icon, name, () => pressed?.Invoke(), Dark.Ink);
        button.Width = button.Height = WorldButton;
        button.CornerRadius = new CornerRadius(WorldButton / 2);
        button.Background = OverWorld;
        button.Focusable = false;
        if (held is not null)
        {
            WatchHolding(button, held);
        }

        return button;
    }

    private static void WatchHolding(Button button, Action<bool> held)
    {
        var isHeld = false;
        void Hold(bool isDown)
        {
            if (isHeld != isDown)
            {
                isHeld = isDown;
                held(isDown);
            }
        }

        button.AddHandler(InputElement.PointerPressedEvent, (_, _) => Hold(true), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        button.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Hold(false), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        button.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => Hold(false), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        button.DetachedFromVisualTree += (_, _) => Hold(false);
    }

    /// <summary>A page: a head with the way back, unless it is one of the main ones, and its content.</summary>
    public static Control PageOf(Control title, Action? back, Control content)
    {
        var head = new DockPanel { Margin = new Thickness(back is null ? 16 : 4, 4, 12, 4), HorizontalSpacing = 4, MinHeight = WorldButton };
        if (back is not null)
        {
            var close = IconButton(PhoneIcons.Back, "Back", back);
            close.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(close, Dock.Left);
            head.Children.Add(close);
        }

        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);
        var page = new DockPanel { Background = Page };
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(content);
        return page;
    }

    public static Control PageOf(string title, Action? back, Control content)
    {
        var text = Line(title, size: back is null ? 24 : 20, isBold: true);
        AutomationProperties.SetHeadingLevel(text, 1);
        return PageOf(text, back, content);
    }

    /// <summary>To a screen reader one thing with a value; the halves of the track beside the thumb would be buttons without names.</summary>
    internal sealed class PlainSlider : Slider
    {
        protected override Type StyleKeyOverride => typeof(Slider);

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(Slider owner) : RangeBaseAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

            protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => [];
        }
    }

    /// <summary>The row it stands in is tapped and says whether it is on; to a screen reader it would be a second stop without a name.</summary>
    private sealed class RowSwitch : ToggleSwitch
    {
        protected override Type StyleKeyOverride => typeof(ToggleSwitch);

        protected override AutomationPeer OnCreateAutomationPeer() => new NoneAutomationPeer(this);
    }
}

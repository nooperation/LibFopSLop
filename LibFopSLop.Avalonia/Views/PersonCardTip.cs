using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// The card about a resident that opens when the pointer rests on them: <c>PersonCardTip.AgentId</c> and <c>PersonCardTip.PersonName</c> on a row.
    /// The profile is read when the card opens. Everything on it is plain text: a tip cannot be clicked.
    /// </summary>
    public static class PersonCardTip
    {
        public const int DelayMilliseconds = 700;

        public static readonly AttachedProperty<Guid> AgentIdProperty = AvaloniaProperty.RegisterAttached<Control, Guid>("AgentId", typeof(PersonCardTip));

        public static readonly AttachedProperty<string?> PersonNameProperty = AvaloniaProperty.RegisterAttached<Control, string?>("PersonName", typeof(PersonCardTip));

        static PersonCardTip()
        {
            AgentIdProperty.Changed.AddClassHandler<Control>((control, change) =>
            {
                control.RemoveHandler(ToolTip.ToolTipOpeningEvent, OnOpening);
                if (change.GetNewValue<Guid>() == Guid.Empty)
                {
                    ToolTip.SetTip(control, null);
                    return;
                }

                // Any tip makes the pointer count; the card takes its place when it opens
                ToolTip.SetTip(control, string.Empty);
                ToolTip.SetShowDelay(control, DelayMilliseconds);
                control.AddHandler(ToolTip.ToolTipOpeningEvent, OnOpening, RoutingStrategies.Direct);
            });
        }

        /// <summary>Set by the main window when it starts.</summary>
        public static MainViewModel? Model { get; set; }

        public static Guid GetAgentId(Control control) => control.GetValue(AgentIdProperty);

        public static void SetAgentId(Control control, Guid value) => control.SetValue(AgentIdProperty, value);

        public static string? GetPersonName(Control control) => control.GetValue(PersonNameProperty);

        public static void SetPersonName(Control control, string? value) => control.SetValue(PersonNameProperty, value);

        private static void OnOpening(object? sender, CancelRoutedEventArgs e)
        {
            if (sender is Control control)
            {
                if (Create(GetAgentId(control), GetPersonName(control) ?? string.Empty) is { } card)
                {
                    ToolTip.SetTip(control, card);
                }
                else
                {
                    e.Cancel = true;
                }
            }
        }

        /// <summary>For diagnostics: opens or closes the tip of the row of a resident in a window, and gives its text.</summary>
        internal static string? OpenOnRow(Visual window, Guid agentId, bool open)
        {
            var row = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => GetAgentId(control) == agentId && control.IsEffectivelyVisible);
            if (row is null)
            {
                return null;
            }

            ToolTip.SetPlacement(row, open ? PlacementMode.Bottom : PlacementMode.Pointer);
            ToolTip.SetIsOpen(row, open);
            return (ToolTip.GetTip(row) as Control)?.GetLogicalDescendants().OfType<TextBlock>().Aggregate(string.Empty, static (text, block) => $"{text}{block.Text}\n");
        }

        /// <summary>The card, which fills itself; null when there may be none.</summary>
        public static Control? Create(Guid agentId, string name)
        {
            if (Model is not { } model || model.MayShowPersonCard(agentId) == false)
            {
                return null;
            }

            var holder = new ContentControl { Content = Build(model.StartPersonCard(agentId, name), null) };
            _ = FillAsync(model, holder, agentId, name);
            return holder;
        }

        private static async Task FillAsync(MainViewModel model, ContentControl holder, Guid agentId, string name)
        {
            if (await model.LoadPersonCardAsync(agentId, name) is not { } card)
            {
                return;
            }

            holder.Content = Build(card, null);
            if (card.ImageId != Guid.Empty && model.Client is { } client
                && await model.Textures.GetTextureAsync(client, card.ImageId, model.SessionToken) is { } picture)
            {
                holder.Content = Build(card, picture);
            }
        }

        private static Grid Build(PersonCard card, IImage? picture)
        {
            var lines = new StackPanel { Spacing = 3 };
            lines.Children.Add(new TextBlock { Text = card.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var fact in card.Facts)
            {
                lines.Children.Add(Line(fact));
            }

            if (card.About.Length > 0)
            {
                lines.Children.Add(Line(card.About));
            }

            if (card.Note.Length > 0)
            {
                var note = Line($"Your note: {card.Note}");
                note.FontStyle = FontStyle.Italic;
                lines.Children.Add(note);
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MaxWidth = 340 };
            if (picture is not null)
            {
                grid.Children.Add(new Border
                {
                    Width = 72,
                    Height = 72,
                    CornerRadius = new CornerRadius(4),
                    ClipToBounds = true,
                    Margin = new Thickness(0, 2, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new Image { Source = picture, Stretch = Stretch.UniformToFill },
                });
            }

            Grid.SetColumn(lines, 1);
            grid.Children.Add(lines);
            return grid;

            static TextBlock Line(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.InSize(12);
        }
    }
}

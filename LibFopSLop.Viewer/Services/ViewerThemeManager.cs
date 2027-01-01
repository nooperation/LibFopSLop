using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Applies a theme's colour palette to the application resources. The palette is the single source
    /// for viewer surfaces, chat colours, and the Fluent control brushes, so a custom theme is coherent
    /// instead of mixing custom text with default control chrome.
    /// </summary>
    public static class ViewerThemeManager
    {
        private const string DisabledInHighContrast = "#9A9A9A";

        private static readonly string[] s_disabledTexts =
        [
            "ButtonForegroundDisabled", "ToggleButtonForegroundDisabled", "ComboBoxForegroundDisabled", "TextControlForegroundDisabled",
            "CheckBoxForegroundUncheckedDisabled", "CheckBoxForegroundCheckedDisabled", "RadioButtonForegroundDisabled",
            "MenuFlyoutItemForegroundDisabled", "ListBoxItemForegroundDisabled", "TabItemHeaderForegroundDisabled",
        ];

        public static event EventHandler? ThemeChanged;

        /// <summary>The time of the day the theme follows; diagnostics act out another one.</summary>
        internal static Func<TimeOnly> Clock { get; set; } = static () => TimeOnly.FromDateTime(TrueTime.Now.LocalDateTime);

        public static ViewerTheme ThemeNow(ViewerSettings settings) => settings.ThemeAt(Clock());

        public static ViewerTheme ActiveTheme { get; private set; } = ViewerTheme.System;

        /// <summary>The high contrast colours are on: chosen here, or chosen in Windows while the theme follows the system.</summary>
        public static bool IsHighContrast { get; private set; }

        public static ViewerColorPalette ActivePalette { get; private set; } = ViewerColorPalette.CreateLight();

        public static void Apply(ViewerSettings settings)
        {
            if (Application.Current is not { } app)
            {
                return;
            }

            var theme = ThemeNow(settings);
            IsHighContrast = theme == ViewerTheme.HighContrast || (theme == ViewerTheme.System && WantsContrast(app));
            var systemDark = app.ActualThemeVariant == ThemeVariant.Dark;
            var variant = theme switch
            {
                ViewerTheme.Light => ThemeVariant.Light,
                ViewerTheme.Dark => ThemeVariant.Dark,
                ViewerTheme.HighContrast => ThemeVariant.Dark,
                ViewerTheme.Custom => settings.CustomColors is { IsDark: true } ? ThemeVariant.Dark : ThemeVariant.Light,
                _ => IsHighContrast ? ThemeVariant.Dark : ThemeVariant.Default,
            };

            app.RequestedThemeVariant = variant;
            if (theme == ViewerTheme.System)
            {
                systemDark = app.ActualThemeVariant == ThemeVariant.Dark;
            }

            var palette = settings.PaletteFor(IsHighContrast ? ViewerTheme.HighContrast : theme, systemDark) ?? ViewerColorPalette.CreateLight();
            ActiveTheme = theme;
            ActivePalette = palette;
            ApplyPalette(app, palette);
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>"High contrast" in the accessibility settings of Windows.</summary>
        private static bool WantsContrast(Application app) =>
            app.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;

        private static void ApplyPalette(Application app, ViewerColorPalette palette)
        {
            var resources = app.Resources;
            Set(resources, "ViewerWindowBackground", palette.WindowBackground);
            Set(resources, "ViewerPanelBackground", palette.PanelBackground);
            Set(resources, "ViewerPanelBorder", palette.PanelBorder);
            Set(resources, "ViewerCardBackground", palette.CardBackground);
            Set(resources, "ViewerCardBorder", palette.CardBorder);
            Set(resources, "ViewerForeground", palette.Foreground);
            Set(resources, "ViewerMutedForeground", palette.MutedForeground);
            Set(resources, "ViewerAccent", palette.Accent);
            Set(resources, "ViewerErrorForeground", palette.ErrorForeground);
            Set(resources, "ViewerWarningForeground", palette.WarningForeground);
            Set(resources, "ViewerSuccessForeground", palette.SuccessForeground);
            Set(resources, "ViewerChatBackground", palette.ChatBackground);
            Set(resources, "ViewerChatMineBackground", palette.ChatMineBackground);
            Set(resources, "ViewerUnreadBackground", UnderTexts(palette.UnreadBackground, palette));
            Set(resources, "ViewerSelectionBackground", SelectionOf(palette));
            Set(resources, "ViewerOnAccent", On(palette.Accent));
            Set(resources, "ViewerOnSuccess", On(palette.SuccessForeground));
            Set(resources, "ViewerFocusBorder", palette.FocusBorder);
            Set(resources, "ViewerDangerBackground", palette.DangerBackground);
            Set(resources, "ViewerControlBackground", palette.ControlBackground);
            Set(resources, "ViewerControlForeground", palette.ControlForeground);
            Set(resources, "ViewerControlBorder", palette.ControlBorder);
            Set(resources, "ViewerControlHoverBackground", palette.ControlHoverBackground);
            Set(resources, "ViewerControlPressedBackground", palette.ControlPressedBackground);
            Set(resources, "ViewerMenuBackground", palette.MenuBackground);
            Set(resources, "ViewerMenuForeground", palette.MenuForeground);

            Set(resources, "ViewerChatText", palette.ChatMessageText);
            Set(resources, "ViewerChatTimestamp", palette.ChatTimestamp);
            Set(resources, "ViewerChatContext", palette.ChatContext);
            Set(resources, "ViewerChatHistoryText", palette.ChatHistoryText);
            Set(resources, "ViewerChatSenderNearby", palette.ChatSenderNearby);
            Set(resources, "ViewerChatSenderPerson", palette.ChatSenderNearby);
            Set(resources, "ViewerChatSenderWhisper", palette.ChatSenderWhisper);
            Set(resources, "ViewerChatSenderShout", palette.ChatSenderShout);
            Set(resources, "ViewerChatSenderDirect", palette.ChatSenderDirect);
            Set(resources, "ViewerChatSenderGroup", palette.ChatSenderGroup);
            Set(resources, "ViewerChatSenderConference", palette.ChatSenderConference);
            Set(resources, "ViewerChatSenderSystem", palette.ChatSenderSystem);
            Set(resources, "ViewerChatSenderServer", palette.ChatSenderServer);
            Set(resources, "ViewerChatSenderNotice", palette.ChatSenderNotice);
            Set(resources, "ViewerChatSenderPresence", palette.ChatSenderPresence);
            Set(resources, "ViewerChatSenderError", palette.ChatSenderError);
            Set(resources, "ViewerChatSenderObject", palette.ChatSenderObject);
            Set(resources, "ViewerChatSenderLinden", palette.ChatSenderLinden);
            Set(resources, "ViewerChatOwnBackground", palette.ChatOwnBackground);
            Set(resources, "ViewerChatSystemBackground", palette.ChatSystemBackground);
            Set(resources, "ViewerChatErrorBackground", palette.ChatErrorBackground);
            Set(resources, "ViewerChatLink", palette.ChatLink);
            Set(resources, "ViewerChatLinkQuery", ReadableIn(palette.ChatLinkQuery, null, palette));
            Set(resources, "ViewerChatMention", palette.ChatMention);
            Set(resources, "ViewerChatMentionBackground", palette.ChatMentionBackground);
            Set(resources, "ViewerChatSelfMentionBackground", palette.ChatSelfMentionBackground);
            Set(resources, "ViewerChatSelfMention", ReadableIn(palette.ChatMention, palette.ChatSelfMentionBackground, palette));
            Set(resources, "ViewerChatAlertText", ReadableIn(palette.ChatMessageText, palette.ChatAlertBackground, palette));
            Set(resources, "ViewerChatAlertBackground", palette.ChatAlertBackground);

            ApplyFluentControlResources(resources, palette);
        }

        /// <summary>
        /// Keeps standard Fluent controls on the same surfaces and text colours as the viewer. These keys
        /// are consumed by Fluent2's button, text box, combo box, list, and flyout templates.
        /// </summary>
        private static void ApplyFluentControlResources(IResourceDictionary resources, ViewerColorPalette palette)
        {
            var selection = SelectionOf(palette);
            var edge = EdgeOf(palette);
            Set(resources, "SystemControlForegroundBaseHighBrush", palette.ControlForeground);
            Set(resources, "SystemControlForegroundBaseMediumBrush", palette.MutedForeground);
            Set(resources, "SystemControlForegroundBaseLowBrush", palette.MutedForeground);
            Set(resources, "SystemControlForegroundAccentBrush", palette.Accent);
            Set(resources, "SystemControlBackgroundAltHighBrush", palette.PanelBackground);
            Set(resources, "SystemControlBackgroundAltMediumLowBrush", palette.ControlBackground);
            Set(resources, "SystemControlBackgroundBaseLowBrush", palette.CardBackground);
            Set(resources, "SystemControlBackgroundChromeMediumLowBrush", palette.MenuBackground);
            Set(resources, "SystemControlBackgroundListLowBrush", palette.ControlHoverBackground);
            Set(resources, "SystemControlHighlightAccentBrush", selection);
            Set(resources, "SystemControlHighlightListAccentLowBrush", selection);
            Set(resources, "SystemControlHighlightListLowBrush", selection);
            Set(resources, "SystemControlHighlightListMediumBrush", palette.ControlHoverBackground);

            Set(resources, "ButtonBackground", palette.ControlBackground);
            Set(resources, "ButtonBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "ButtonBackgroundPressed", palette.ControlPressedBackground);
            Set(resources, "ButtonForeground", palette.ControlForeground);
            Set(resources, "ButtonForegroundPointerOver", palette.ControlForeground);
            Set(resources, "ButtonForegroundPressed", palette.ControlForeground);
            Set(resources, "ButtonBorderBrush", palette.ControlBorder);
            Set(resources, "ButtonBorderBrushPointerOver", palette.Accent);
            Set(resources, "ButtonBorderBrushPressed", palette.Accent);

            Set(resources, "TextControlBackground", palette.ControlBackground);
            Set(resources, "TextControlBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "TextControlBackgroundFocused", palette.ControlBackground);
            Set(resources, "TextControlForeground", palette.ControlForeground);
            Set(resources, "TextControlForegroundPointerOver", palette.ControlForeground);
            Set(resources, "TextControlForegroundFocused", palette.ControlForeground);
            Set(resources, "TextControlBorderBrush", edge);
            Set(resources, "TextControlBorderBrushPointerOver", palette.Accent);
            Set(resources, "TextControlBorderBrushFocused", palette.Accent);
            Set(resources, "TextControlPlaceholderForeground", palette.MutedForeground);

            Set(resources, "ComboBoxBackground", palette.ControlBackground);
            Set(resources, "ComboBoxBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "ComboBoxBackgroundPressed", palette.ControlPressedBackground);
            Set(resources, "ComboBoxForeground", palette.ControlForeground);
            Set(resources, "ComboBoxForegroundPointerOver", palette.ControlForeground);
            Set(resources, "ComboBoxForegroundPressed", palette.ControlForeground);
            Set(resources, "ComboBoxBorderBrush", edge);
            Set(resources, "ComboBoxBorderBrushPointerOver", palette.Accent);
            Set(resources, "ComboBoxBorderBrushPressed", palette.Accent);

            Set(resources, "MenuFlyoutPresenterBackground", palette.MenuBackground);
            Set(resources, "MenuFlyoutPresenterBorderBrush", palette.ControlBorder);
            Set(resources, "MenuFlyoutItemForeground", palette.MenuForeground);
            Set(resources, "MenuFlyoutItemBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "MenuFlyoutItemBackgroundPressed", palette.ControlPressedBackground);
            Set(resources, "MenuFlyoutItemForegroundPointerOver", palette.MenuForeground);
            Set(resources, "MenuFlyoutItemForegroundPressed", palette.MenuForeground);

            Set(resources, "ListBoxBackground", palette.PanelBackground);
            Set(resources, "ListBoxForeground", palette.Foreground);
            // The theme makes the chosen tab the paler one
            Set(resources, "TabItemHeaderForeground", palette.MutedForeground);
            Set(resources, "TabItemHeaderForegroundPointerOver", palette.Foreground);
            Set(resources, "TabItemHeaderForegroundPressed", palette.Foreground);
            Set(resources, "TabItemHeaderForegroundSelected", palette.Foreground);
            Set(resources, "ListBoxItemForeground", palette.Foreground);
            Set(resources, "ListBoxItemForegroundPointerOver", palette.Foreground);
            Set(resources, "ListBoxItemBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "ListBoxItemBackgroundSelected", selection);
            Set(resources, "ListBoxItemForegroundSelected", palette.Foreground);

            // The theme's own are so dim that they cannot be read in the high contrast theme
            foreach (var key in s_disabledTexts)
            {
                if (IsHighContrast)
                {
                    Set(resources, key, DisabledInHighContrast);
                }
                else
                {
                    resources.Remove(key);
                }
            }

            Set(resources, "ToolTipBackground", palette.MenuBackground);
            Set(resources, "ToolTipForeground", palette.MenuForeground);
        }

        /// <summary>A selected row holds quiet and coloured texts too, and they must stay readable.</summary>
        internal static string? SelectionOf(ViewerColorPalette palette) => UnderTexts(palette.SelectionBackground, palette);

        internal static string? UnderTexts(string? background, ViewerColorPalette palette)
        {
            return PaletteColor.TryParse(background, out var color) && PaletteColor.TryParse(palette.PanelBackground, out var panel)
                ? PaletteColor.Format(ReadableColors.Behind(color, panel, [.. Parse(
                    palette.Foreground,
                    palette.MutedForeground,
                    palette.Accent,
                    palette.ErrorForeground,
                    palette.WarningForeground,
                    palette.SuccessForeground)]))
                : background;
        }

        /// <summary>The edge of a box to type in or choose from: without it the box cannot be seen.</summary>
        internal static string? EdgeOf(ViewerColorPalette palette)
        {
            return PaletteColor.TryParse(palette.ControlBorder, out var border) && PaletteColor.TryParse(palette.ControlBackground, out var background)
                ? PaletteColor.Format(ReadableColors.Readable(border, background, ReadableColors.ForEdges))
                : palette.ControlBorder;
        }

        internal static string? On(string? background) =>
            PaletteColor.TryParse(background, out var color) ? PaletteColor.Format(ReadableColors.On(color)) : null;

        /// <param name="behind">A colour, perhaps see-through, between the text and the chat.</param>
        internal static string? ReadableIn(string? text, string? behind, ViewerColorPalette palette)
        {
            if (PaletteColor.TryParse(text, out var color) == false || PaletteColor.TryParse(palette.ChatBackground, out var chat) == false)
            {
                return text;
            }

            var background = PaletteColor.TryParse(behind, out var between) ? ReadableColors.Over(between, chat) : chat;
            return PaletteColor.Format(ReadableColors.Readable(color, background));
        }

        private static IEnumerable<Color> Parse(params string?[] colors)
        {
            foreach (var text in colors)
            {
                if (PaletteColor.TryParse(text, out var color))
                {
                    yield return color;
                }
            }
        }

        private static void Set(IResourceDictionary resources, string key, string? value)
        {
            if (PaletteColor.TryParse(value, out var color) == true)
            {
                resources[key] = new SolidColorBrush(color);
            }
        }
    }
}

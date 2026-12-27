using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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
        public static event EventHandler? ThemeChanged;

        /// <summary>The time of the day the theme follows; diagnostics act out another one.</summary>
        internal static Func<TimeOnly> Clock { get; set; } = static () => TimeOnly.FromDateTime(TrueTime.Now.LocalDateTime);

        public static ViewerTheme ThemeNow(ViewerSettings settings) => settings.ThemeAt(Clock());

        public static ViewerTheme ActiveTheme { get; private set; } = ViewerTheme.System;
        public static ViewerColorPalette ActivePalette { get; private set; } = ViewerColorPalette.CreateLight();

        public static void Apply(ViewerSettings settings)
        {
            if (Application.Current is not { } app)
            {
                return;
            }

            var theme = ThemeNow(settings);
            var systemDark = app.ActualThemeVariant == ThemeVariant.Dark;
            var variant = theme switch
            {
                ViewerTheme.Light => ThemeVariant.Light,
                ViewerTheme.Dark => ThemeVariant.Dark,
                ViewerTheme.HighContrast => ThemeVariant.Dark,
                ViewerTheme.Custom => settings.CustomColors is { IsDark: true } ? ThemeVariant.Dark : ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };

            app.RequestedThemeVariant = variant;
            if (theme == ViewerTheme.System)
            {
                systemDark = app.ActualThemeVariant == ThemeVariant.Dark;
            }

            var palette = settings.PaletteFor(theme, systemDark) ?? ViewerColorPalette.CreateLight();
            ActiveTheme = theme;
            ActivePalette = palette;
            ApplyPalette(app, palette);
            ThemeChanged?.Invoke(null, EventArgs.Empty);
        }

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
            Set(resources, "ViewerUnreadBackground", palette.UnreadBackground);
            Set(resources, "ViewerSelectionBackground", palette.SelectionBackground);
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
            Set(resources, "ViewerChatLinkQuery", palette.ChatLinkQuery);
            Set(resources, "ViewerChatMention", palette.ChatMention);
            Set(resources, "ViewerChatMentionBackground", palette.ChatMentionBackground);
            Set(resources, "ViewerChatSelfMentionBackground", palette.ChatSelfMentionBackground);
            Set(resources, "ViewerChatAlertBackground", palette.ChatAlertBackground);

            ApplyFluentControlResources(resources, palette);
        }

        /// <summary>
        /// Keeps standard Fluent controls on the same surfaces and text colours as the viewer. These keys
        /// are consumed by Fluent2's button, text box, combo box, list, and flyout templates.
        /// </summary>
        private static void ApplyFluentControlResources(IResourceDictionary resources, ViewerColorPalette palette)
        {
            Set(resources, "SystemControlForegroundBaseHighBrush", palette.ControlForeground);
            Set(resources, "SystemControlForegroundBaseMediumBrush", palette.MutedForeground);
            Set(resources, "SystemControlForegroundBaseLowBrush", palette.MutedForeground);
            Set(resources, "SystemControlForegroundAccentBrush", palette.Accent);
            Set(resources, "SystemControlBackgroundAltHighBrush", palette.PanelBackground);
            Set(resources, "SystemControlBackgroundAltMediumLowBrush", palette.ControlBackground);
            Set(resources, "SystemControlBackgroundBaseLowBrush", palette.CardBackground);
            Set(resources, "SystemControlBackgroundChromeMediumLowBrush", palette.MenuBackground);
            Set(resources, "SystemControlBackgroundListLowBrush", palette.ControlHoverBackground);
            Set(resources, "SystemControlHighlightAccentBrush", palette.SelectionBackground);
            Set(resources, "SystemControlHighlightListAccentLowBrush", palette.SelectionBackground);
            Set(resources, "SystemControlHighlightListLowBrush", palette.SelectionBackground);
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
            Set(resources, "TextControlBorderBrush", palette.ControlBorder);
            Set(resources, "TextControlBorderBrushPointerOver", palette.Accent);
            Set(resources, "TextControlBorderBrushFocused", palette.Accent);
            Set(resources, "TextControlPlaceholderForeground", palette.MutedForeground);

            Set(resources, "ComboBoxBackground", palette.ControlBackground);
            Set(resources, "ComboBoxBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "ComboBoxBackgroundPressed", palette.ControlPressedBackground);
            Set(resources, "ComboBoxForeground", palette.ControlForeground);
            Set(resources, "ComboBoxForegroundPointerOver", palette.ControlForeground);
            Set(resources, "ComboBoxForegroundPressed", palette.ControlForeground);
            Set(resources, "ComboBoxBorderBrush", palette.ControlBorder);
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
            Set(resources, "ListBoxItemForeground", palette.Foreground);
            Set(resources, "ListBoxItemForegroundPointerOver", palette.Foreground);
            Set(resources, "ListBoxItemBackgroundPointerOver", palette.ControlHoverBackground);
            Set(resources, "ListBoxItemBackgroundSelected", palette.SelectionBackground);
            Set(resources, "ListBoxItemForegroundSelected", palette.Foreground);

            Set(resources, "ToolTipBackground", palette.MenuBackground);
            Set(resources, "ToolTipForeground", palette.MenuForeground);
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

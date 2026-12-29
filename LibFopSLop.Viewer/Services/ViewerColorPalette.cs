using System.Text.Json.Serialization;
using Avalonia.Media;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// One complete set of viewer and chat colours. Each viewer theme owns a palette; a custom theme
    /// uses the same shape, so the preferences editor can change any colour without special cases.
    /// </summary>
    public sealed class ViewerColorPalette
    {
        public string? WindowBackground { get; set; }
        public string? PanelBackground { get; set; }
        public string? PanelBorder { get; set; }
        public string? CardBackground { get; set; }
        public string? CardBorder { get; set; }
        public string? Foreground { get; set; }
        public string? MutedForeground { get; set; }
        public string? Accent { get; set; }
        public string? ErrorForeground { get; set; }
        public string? WarningForeground { get; set; }
        public string? SuccessForeground { get; set; }
        public string? ChatBackground { get; set; }
        public string? ChatMineBackground { get; set; }
        public string? UnreadBackground { get; set; }
        public string? SelectionBackground { get; set; }
        public string? FocusBorder { get; set; }
        public string? DangerBackground { get; set; }
        public string? ControlBackground { get; set; }
        public string? ControlForeground { get; set; }
        public string? ControlBorder { get; set; }
        public string? ControlHoverBackground { get; set; }
        public string? ControlPressedBackground { get; set; }
        public string? MenuBackground { get; set; }
        public string? MenuForeground { get; set; }

        public string? ChatMessageText { get; set; }
        public string? ChatTimestamp { get; set; }
        public string? ChatContext { get; set; }
        public string? ChatHistoryText { get; set; }
        public string? ChatSenderNearby { get; set; }
        public string? ChatSenderWhisper { get; set; }
        public string? ChatSenderShout { get; set; }
        public string? ChatSenderDirect { get; set; }
        public string? ChatSenderGroup { get; set; }
        public string? ChatSenderConference { get; set; }
        public string? ChatSenderSystem { get; set; }
        public string? ChatSenderServer { get; set; }
        public string? ChatSenderNotice { get; set; }
        public string? ChatSenderPresence { get; set; }
        public string? ChatSenderError { get; set; }
        public string? ChatSenderObject { get; set; }
        public string? ChatSenderLinden { get; set; }
        public string? ChatOwnBackground { get; set; }
        public string? ChatSystemBackground { get; set; }
        public string? ChatErrorBackground { get; set; }
        public string? ChatLink { get; set; }
        public string? ChatLinkQuery { get; set; }
        public string? ChatMention { get; set; }
        public string? ChatMentionBackground { get; set; }
        public string? ChatSelfMentionBackground { get; set; }
        public string? ChatAlertBackground { get; set; }

        /// <summary>True when the window background is dark, so Fluent's control chrome matches the palette.</summary>
        [JsonIgnore]
        public bool IsDark => PaletteColor.Luminance(WindowBackground) < 0.5;

        /// <summary>The fields are strings, so a shallow copy is a complete independent palette.</summary>
        public ViewerColorPalette Clone()
        {
            return (ViewerColorPalette)MemberwiseClone();
        }

        public static ViewerColorPalette CreateLight()
        {
            return new ViewerColorPalette
            {
                WindowBackground = "#F3F4F7",
                PanelBackground = "#FFFFFF",
                PanelBorder = "#D6D9E0",
                CardBackground = "#FFFFFF",
                CardBorder = "#C9CDD6",
                Foreground = "#1B1B1F",
                MutedForeground = "#565C6B",
                Accent = "#0F6CBD",
                ErrorForeground = "#A4262C",
                WarningForeground = "#7A4B00",
                SuccessForeground = "#1B6E3C",
                ChatBackground = "#FFFFFF",
                ChatMineBackground = "#E8F1FD",
                UnreadBackground = "#DCE9FB",
                SelectionBackground = "#CBE1FA",
                FocusBorder = "#0F6CBD",
                DangerBackground = "#FDECEC",
                ControlBackground = "#FFFFFF",
                ControlForeground = "#1B1B1F",
                ControlBorder = "#C9CDD6",
                ControlHoverBackground = "#E8EEF7",
                ControlPressedBackground = "#D7E4F4",
                MenuBackground = "#FFFFFF",
                MenuForeground = "#1B1B1F",
                ChatMessageText = "#1B1B1F",
                ChatTimestamp = "#5F6775",
                ChatContext = "#46505F",
                ChatHistoryText = "#6B7280",
                ChatSenderNearby = "#0B5CAD",
                ChatSenderWhisper = "#6B3FA0",
                ChatSenderShout = "#8A4B00",
                ChatSenderDirect = "#146C43",
                ChatSenderGroup = "#8A2D68",
                ChatSenderConference = "#0F6E78",
                ChatSenderSystem = "#4B5563",
                ChatSenderServer = "#8A4B00",
                ChatSenderNotice = "#6B5200",
                ChatSenderPresence = "#3F5F7F",
                ChatSenderError = "#A4262C",
                ChatSenderObject = "#8A4B00",
                ChatSenderLinden = "#146C43",
                ChatOwnBackground = "#140F6CBD",
                ChatSystemBackground = "#14E0A800",
                ChatErrorBackground = "#18C0392B",
                ChatLink = "#0F62C8",
                ChatLinkQuery = "#6B7280",
                ChatMention = "#0F62C8",
                ChatMentionBackground = "#260F6CBD",
                ChatSelfMentionBackground = "#59FFD800",
                ChatAlertBackground = "#FFB8EA",
            };
        }

        public static ViewerColorPalette CreateDark()
        {
            return new ViewerColorPalette
            {
                WindowBackground = "#16181D",
                PanelBackground = "#1E2128",
                PanelBorder = "#3A3F4B",
                CardBackground = "#1E2128",
                CardBorder = "#454B59",
                Foreground = "#F2F3F5",
                MutedForeground = "#AAB1BE",
                Accent = "#6EA8FE",
                ErrorForeground = "#FF8A80",
                WarningForeground = "#FFC46B",
                SuccessForeground = "#7DDCA4",
                ChatBackground = "#1E2128",
                ChatMineBackground = "#24344A",
                UnreadBackground = "#2C3E57",
                SelectionBackground = "#34506F",
                FocusBorder = "#6EA8FE",
                DangerBackground = "#3A2224",
                ControlBackground = "#262A33",
                ControlForeground = "#F2F3F5",
                ControlBorder = "#4A5160",
                ControlHoverBackground = "#303642",
                ControlPressedBackground = "#3A424F",
                MenuBackground = "#23262E",
                MenuForeground = "#F2F3F5",
                ChatMessageText = "#F2F3F5",
                ChatTimestamp = "#B7BEC9",
                ChatContext = "#CDD3DC",
                ChatHistoryText = "#9AA3B1",
                ChatSenderNearby = "#7DB8FF",
                ChatSenderWhisper = "#C9A7FF",
                ChatSenderShout = "#FFC46B",
                ChatSenderDirect = "#7DDCA4",
                ChatSenderGroup = "#F2A7D4",
                ChatSenderConference = "#7FE0E8",
                ChatSenderSystem = "#CDD3DC",
                ChatSenderServer = "#FFB07A",
                ChatSenderNotice = "#FDE68A",
                ChatSenderPresence = "#A9C7E8",
                ChatSenderError = "#FF8A80",
                ChatSenderObject = "#FFC46B",
                ChatSenderLinden = "#7DDCA4",
                ChatOwnBackground = "#332F5B8C",
                ChatSystemBackground = "#33B8860B",
                ChatErrorBackground = "#33B22222",
                ChatLink = "#4DD1FF",
                ChatLinkQuery = "#808080",
                ChatMention = "#4DD1FF",
                ChatMentionBackground = "#26D1E8FA",
                ChatSelfMentionBackground = "#59FFFF00",
                ChatAlertBackground = "#8A1F72",
            };
        }

        public static ViewerColorPalette CreateHighContrast()
        {
            return new ViewerColorPalette
            {
                WindowBackground = "#000000",
                PanelBackground = "#000000",
                PanelBorder = "#FFFFFF",
                CardBackground = "#000000",
                CardBorder = "#FFFFFF",
                Foreground = "#FFFFFF",
                MutedForeground = "#E6E6E6",
                Accent = "#FFFF00",
                ErrorForeground = "#FF6666",
                WarningForeground = "#FFFF66",
                SuccessForeground = "#66FF99",
                ChatBackground = "#000000",
                ChatMineBackground = "#000000",
                UnreadBackground = "#000000",
                SelectionBackground = "#444400",
                FocusBorder = "#FFFF00",
                DangerBackground = "#000000",
                ControlBackground = "#000000",
                ControlForeground = "#FFFFFF",
                ControlBorder = "#FFFFFF",
                ControlHoverBackground = "#333300",
                ControlPressedBackground = "#666600",
                MenuBackground = "#000000",
                MenuForeground = "#FFFFFF",
                ChatMessageText = "#FFFFFF",
                ChatTimestamp = "#E6E6E6",
                ChatContext = "#FFFFFF",
                ChatHistoryText = "#CCCCCC",
                ChatSenderNearby = "#66CCFF",
                ChatSenderWhisper = "#CC99FF",
                ChatSenderShout = "#FFCC66",
                ChatSenderDirect = "#66FF99",
                ChatSenderGroup = "#FF99CC",
                ChatSenderConference = "#66FFFF",
                ChatSenderSystem = "#FFFFFF",
                ChatSenderServer = "#FFAA66",
                ChatSenderNotice = "#FFFF66",
                ChatSenderPresence = "#99CCFF",
                ChatSenderError = "#FF6666",
                ChatSenderObject = "#FFCC66",
                ChatSenderLinden = "#66FF99",
                ChatOwnBackground = "#00000000",
                ChatSystemBackground = "#00000000",
                ChatErrorBackground = "#330000",
                ChatLink = "#00FFFF",
                ChatLinkQuery = "#C0C0C0",
                ChatMention = "#00FFFF",
                ChatMentionBackground = "#40FFFFFF",
                ChatSelfMentionBackground = "#80FFFF00",
                ChatAlertBackground = "#A0007A",
            };
        }

        public static ViewerColorPalette CreateCustom()
        {
            return new ViewerColorPalette
            {
                WindowBackground = "#10131A",
                PanelBackground = "#191D26",
                PanelBorder = "#3B4352",
                CardBackground = "#191D26",
                CardBorder = "#475061",
                Foreground = "#F4F6FA",
                MutedForeground = "#B4BCC9",
                Accent = "#8AB4F8",
                ErrorForeground = "#FF9B90",
                WarningForeground = "#FFD27A",
                SuccessForeground = "#8BE6B0",
                ChatBackground = "#191D26",
                ChatMineBackground = "#22334D",
                UnreadBackground = "#283B59",
                SelectionBackground = "#355578",
                FocusBorder = "#8AB4F8",
                DangerBackground = "#3A2224",
                ControlBackground = "#242A35",
                ControlForeground = "#F4F6FA",
                ControlBorder = "#4A5568",
                ControlHoverBackground = "#2E3543",
                ControlPressedBackground = "#394254",
                MenuBackground = "#20252F",
                MenuForeground = "#F4F6FA",
                ChatMessageText = "#F4F6FA",
                ChatTimestamp = "#BDC5D2",
                ChatContext = "#D2D8E2",
                ChatHistoryText = "#9EA8B8",
                ChatSenderNearby = "#8CC2FF",
                ChatSenderWhisper = "#D0B0FF",
                ChatSenderShout = "#FFCE7A",
                ChatSenderDirect = "#8BE6B0",
                ChatSenderGroup = "#F5B3DA",
                ChatSenderConference = "#8AEAF2",
                ChatSenderSystem = "#D2D8E2",
                ChatSenderServer = "#FFBB88",
                ChatSenderNotice = "#FFEAA0",
                ChatSenderPresence = "#B2CDEC",
                ChatSenderError = "#FF9B90",
                ChatSenderObject = "#FFCE7A",
                ChatSenderLinden = "#8BE6B0",
                ChatOwnBackground = "#332E5B8C",
                ChatSystemBackground = "#33B8860B",
                ChatErrorBackground = "#33B22222",
                ChatLink = "#4DD1FF",
                ChatLinkQuery = "#808080",
                ChatMention = "#4DD1FF",
                ChatMentionBackground = "#26D1E8FA",
                ChatSelfMentionBackground = "#59FFFF00",
                ChatAlertBackground = "#8A1F72",
            };
        }

        /// <summary>Fills missing or invalid fields from a known-good palette, normalising every value.</summary>
        public static ViewerColorPalette Fill(ViewerColorPalette? palette, ViewerColorPalette defaults)
        {
            palette ??= new ViewerColorPalette();
            palette.WindowBackground = PaletteColor.Normalize(palette.WindowBackground, defaults.WindowBackground!);
            palette.PanelBackground = PaletteColor.Normalize(palette.PanelBackground, defaults.PanelBackground!);
            palette.PanelBorder = PaletteColor.Normalize(palette.PanelBorder, defaults.PanelBorder!);
            palette.CardBackground = PaletteColor.Normalize(palette.CardBackground, defaults.CardBackground!);
            palette.CardBorder = PaletteColor.Normalize(palette.CardBorder, defaults.CardBorder!);
            palette.Foreground = PaletteColor.Normalize(palette.Foreground, defaults.Foreground!);
            palette.MutedForeground = PaletteColor.Normalize(palette.MutedForeground, defaults.MutedForeground!);
            palette.Accent = PaletteColor.Normalize(palette.Accent, defaults.Accent!);
            palette.ErrorForeground = PaletteColor.Normalize(palette.ErrorForeground, defaults.ErrorForeground!);
            palette.WarningForeground = PaletteColor.Normalize(palette.WarningForeground, defaults.WarningForeground!);
            palette.SuccessForeground = PaletteColor.Normalize(palette.SuccessForeground, defaults.SuccessForeground!);
            palette.ChatBackground = PaletteColor.Normalize(palette.ChatBackground, defaults.ChatBackground!);
            palette.ChatMineBackground = PaletteColor.Normalize(palette.ChatMineBackground, defaults.ChatMineBackground!);
            palette.UnreadBackground = PaletteColor.Normalize(palette.UnreadBackground, defaults.UnreadBackground!);
            palette.SelectionBackground = PaletteColor.Normalize(palette.SelectionBackground, defaults.SelectionBackground!);
            palette.FocusBorder = PaletteColor.Normalize(palette.FocusBorder, defaults.FocusBorder!);
            palette.DangerBackground = PaletteColor.Normalize(palette.DangerBackground, defaults.DangerBackground!);
            palette.ControlBackground = PaletteColor.Normalize(palette.ControlBackground, defaults.ControlBackground!);
            palette.ControlForeground = PaletteColor.Normalize(palette.ControlForeground, defaults.ControlForeground!);
            palette.ControlBorder = PaletteColor.Normalize(palette.ControlBorder, defaults.ControlBorder!);
            palette.ControlHoverBackground = PaletteColor.Normalize(palette.ControlHoverBackground, defaults.ControlHoverBackground!);
            palette.ControlPressedBackground = PaletteColor.Normalize(palette.ControlPressedBackground, defaults.ControlPressedBackground!);
            palette.MenuBackground = PaletteColor.Normalize(palette.MenuBackground, defaults.MenuBackground!);
            palette.MenuForeground = PaletteColor.Normalize(palette.MenuForeground, defaults.MenuForeground!);
            palette.ChatMessageText = PaletteColor.Normalize(palette.ChatMessageText, defaults.ChatMessageText!);
            palette.ChatTimestamp = PaletteColor.Normalize(palette.ChatTimestamp, defaults.ChatTimestamp!);
            palette.ChatContext = PaletteColor.Normalize(palette.ChatContext, defaults.ChatContext!);
            palette.ChatHistoryText = PaletteColor.Normalize(palette.ChatHistoryText, defaults.ChatHistoryText!);
            palette.ChatSenderNearby = PaletteColor.Normalize(palette.ChatSenderNearby, defaults.ChatSenderNearby!);
            palette.ChatSenderWhisper = PaletteColor.Normalize(palette.ChatSenderWhisper, defaults.ChatSenderWhisper!);
            palette.ChatSenderShout = PaletteColor.Normalize(palette.ChatSenderShout, defaults.ChatSenderShout!);
            palette.ChatSenderDirect = PaletteColor.Normalize(palette.ChatSenderDirect, defaults.ChatSenderDirect!);
            palette.ChatSenderGroup = PaletteColor.Normalize(palette.ChatSenderGroup, defaults.ChatSenderGroup!);
            palette.ChatSenderConference = PaletteColor.Normalize(palette.ChatSenderConference, defaults.ChatSenderConference!);
            palette.ChatSenderSystem = PaletteColor.Normalize(palette.ChatSenderSystem, defaults.ChatSenderSystem!);
            palette.ChatSenderServer = PaletteColor.Normalize(palette.ChatSenderServer, defaults.ChatSenderServer!);
            palette.ChatSenderNotice = PaletteColor.Normalize(palette.ChatSenderNotice, defaults.ChatSenderNotice!);
            palette.ChatSenderPresence = PaletteColor.Normalize(palette.ChatSenderPresence, defaults.ChatSenderPresence!);
            palette.ChatSenderError = PaletteColor.Normalize(palette.ChatSenderError, defaults.ChatSenderError!);
            palette.ChatSenderObject = PaletteColor.Normalize(palette.ChatSenderObject, defaults.ChatSenderObject!);
            palette.ChatSenderLinden = PaletteColor.Normalize(palette.ChatSenderLinden, defaults.ChatSenderLinden!);
            palette.ChatOwnBackground = PaletteColor.Normalize(palette.ChatOwnBackground, defaults.ChatOwnBackground!);
            palette.ChatSystemBackground = PaletteColor.Normalize(palette.ChatSystemBackground, defaults.ChatSystemBackground!);
            palette.ChatErrorBackground = PaletteColor.Normalize(palette.ChatErrorBackground, defaults.ChatErrorBackground!);
            palette.ChatLink = PaletteColor.Normalize(palette.ChatLink, defaults.ChatLink!);
            palette.ChatLinkQuery = PaletteColor.Normalize(palette.ChatLinkQuery, defaults.ChatLinkQuery!);
            palette.ChatMention = PaletteColor.Normalize(palette.ChatMention, defaults.ChatMention!);
            palette.ChatMentionBackground = PaletteColor.Normalize(palette.ChatMentionBackground, defaults.ChatMentionBackground!);
            palette.ChatSelfMentionBackground = PaletteColor.Normalize(palette.ChatSelfMentionBackground, defaults.ChatSelfMentionBackground!);
            palette.ChatAlertBackground = PaletteColor.Normalize(palette.ChatAlertBackground, defaults.ChatAlertBackground!);
            return palette;
        }
    }

    /// <summary>Parsing and formatting shared by the palette loader and the preferences colour editor.</summary>
    public static class PaletteColor
    {
        public static bool TryParse(string? text, out Color color)
        {
            color = default;
            return string.IsNullOrWhiteSpace(text) == false
                && Color.TryParse(text.Trim(), out color);
        }

        public static string Normalize(string? text, string fallback)
        {
            return TryParse(text, out var color) ? Format(color) : fallback;
        }

        public static string Format(Color color)
        {
            return color.A == 255
                ? FormattableString.Invariant($"#{color.R:X2}{color.G:X2}{color.B:X2}")
                : FormattableString.Invariant($"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}");
        }

        public static double Luminance(string? text)
        {
            if (TryParse(text, out var color) == false)
            {
                return 1;
            }

            return (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        }
    }
}

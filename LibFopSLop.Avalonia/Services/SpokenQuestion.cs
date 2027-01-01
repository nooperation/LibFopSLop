using Avalonia.Automation;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// A screen reader says the title of a window that opens and the control that has the focus, but not the text between them.
    /// </summary>
    public static class SpokenQuestion
    {
        /// <summary>Has the text of a question read with the control the window begins at.</summary>
        public static void Explain(Control first, params string?[] texts)
        {
            AutomationProperties.SetHelpText(first, Join([.. texts, AutomationProperties.GetHelpText(first)]));
        }

        internal static string Join(IEnumerable<string?> texts) =>
            string.Join(' ', texts.Select(static text => text?.Trim() ?? string.Empty).Where(static text => text.Length > 0));
    }
}

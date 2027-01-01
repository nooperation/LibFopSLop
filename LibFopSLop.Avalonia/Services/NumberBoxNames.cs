using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Who tabs to a number box lands in the text box inside it, which knows neither the name nor the limits of the number box:
    /// a screen reader said "edit" and nothing else. This tells it both, for every number box there is.
    /// </summary>
    public static class NumberBoxNames
    {
        private static bool s_isStarted;

        public static void Start()
        {
            if (s_isStarted)
            {
                return;
            }

            s_isStarted = true;
            TemplatedControl.TemplateAppliedEvent.AddClassHandler<NumericUpDown>(static (box, e) => Tell(box, e.NameScope.Find<TextBox>("PART_TextBox")));
            AutomationProperties.NameProperty.Changed.AddClassHandler<NumericUpDown>(static (box, _) => Tell(box, Inner(box)));
            AutomationProperties.HelpTextProperty.Changed.AddClassHandler<NumericUpDown>(static (box, _) => Tell(box, Inner(box)));
            NumericUpDown.MinimumProperty.Changed.AddClassHandler<NumericUpDown>(static (box, _) => Tell(box, Inner(box)));
            NumericUpDown.MaximumProperty.Changed.AddClassHandler<NumericUpDown>(static (box, _) => Tell(box, Inner(box)));
        }

        /// <summary>What a screen reader adds to the name of the box.</summary>
        public static string Help(string? help, decimal least, decimal most)
        {
            var limits = (least > decimal.MinValue, most < decimal.MaxValue) switch
            {
                (true, true) => $"From {Number(least)} to {Number(most)}.",
                (true, false) => $"At least {Number(least)}.",
                (false, true) => $"At most {Number(most)}.",
                _ => string.Empty,
            };
            return $"{help?.Trim()} {limits}".Trim();

            static string Number(decimal value) => value.ToString("0.#####", CultureInfo.CurrentCulture);
        }

        private static TextBox? Inner(NumericUpDown box) => box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();

        private static void Tell(NumericUpDown box, TextBox? text)
        {
            if (text is not null)
            {
                AutomationProperties.SetName(text, AutomationProperties.GetName(box) ?? string.Empty);
                AutomationProperties.SetHelpText(text, Help(AutomationProperties.GetHelpText(box), box.Minimum, box.Maximum));
            }
        }
    }
}

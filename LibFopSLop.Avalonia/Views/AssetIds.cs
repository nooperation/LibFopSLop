using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// Text boxes for the id of a texture or material. Whoever knows an id can use the thing it belongs to, so an id that may
    /// not be copied is not shown. The box stays empty and says why, and still gives the id back when values are applied.
    /// </summary>
    public static class AssetIds
    {
        public const string HiddenText = "Hidden: you may not copy it";

        private static readonly AttachedProperty<Guid> s_hidden = AvaloniaProperty.RegisterAttached<TextBox, Guid>("Hidden", typeof(AssetIds));

        public static void Show(TextBox box, Guid id, bool mayCopy)
        {
            var hide = mayCopy == false && id != Guid.Empty;
            box.SetValue(s_hidden, hide ? id : Guid.Empty);
            box.Text = hide ? string.Empty : id.ToString("D");
            box.PlaceholderText = hide ? HiddenText : null;
            AutomationProperties.SetHelpText(box, hide ? HiddenText : null);
        }

        public static void Clear(TextBox box)
        {
            Show(box, Guid.Empty, mayCopy: true);
            box.Text = string.Empty;
        }

        /// <summary>The id in the box. An empty box stands for the hidden id, if there is one.</summary>
        public static bool TryRead(TextBox box, out Guid id)
        {
            if (string.IsNullOrWhiteSpace(box.Text) && box.GetValue(s_hidden) is var hidden && hidden != Guid.Empty)
            {
                id = hidden;
                return true;
            }

            return Guid.TryParse(box.Text, out id);
        }
    }
}

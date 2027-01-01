using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// For settings somebody may see and not change, such as the rules of other people's land. Disabled controls are pale, the
    /// Tab key leaves them out and their text cannot be copied. With <c>Facts.CanChange</c> false, for a control or all in it,
    /// they can be reached and read, and keep their value. <c>IsEnabled</c> is for what has no meaning at the moment.
    /// </summary>
    public static class Facts
    {
        public static readonly AttachedProperty<bool> CanChangeProperty =
            AvaloniaProperty.RegisterAttached<Control, bool>("CanChange", typeof(Facts), defaultValue: true, inherits: true);

        internal const string PseudoClass = ":fact";

        static Facts()
        {
            CanChangeProperty.Changed.AddClassHandler<TextBox>(static (box, e) => box.SetCurrentValue(TextBox.IsReadOnlyProperty, e.GetNewValue<bool>() == false));
            CanChangeProperty.Changed.AddClassHandler<NumericUpDown>(static (box, e) =>
            {
                box.SetCurrentValue(NumericUpDown.IsReadOnlyProperty, e.GetNewValue<bool>() == false);
                box.SetCurrentValue(NumericUpDown.AllowSpinProperty, e.GetNewValue<bool>());
                box.SetCurrentValue(NumericUpDown.ShowButtonSpinnerProperty, e.GetNewValue<bool>());
            });
        }

        public static bool GetCanChange(Control control) => control.GetValue(CanChangeProperty);

        public static void SetCanChange(Control control, bool value) => control.SetValue(CanChangeProperty, value);

        /// <summary>A text field tells by itself that it is read-only; the others say it in their description.</summary>
        internal static void Describe(Control control, bool canChange, ref string? ownHelp)
        {
            if (canChange)
            {
                control.SetCurrentValue(AutomationProperties.HelpTextProperty, ownHelp);
                return;
            }

            ownHelp = AutomationProperties.GetHelpText(control);
            control.SetCurrentValue(AutomationProperties.HelpTextProperty, string.IsNullOrEmpty(ownHelp) ? "Read-only" : $"Read-only. {ownHelp}");
        }
    }

    /// <summary>
    /// A value beside its label. Who comes to it with the Tab key hears only the value ("0, 0, 0"), and the peer of a text takes
    /// no other name; this one says what <see cref="AutomationProperties.NameProperty"/> has, such as "Position: 0, 0, 0".
    /// </summary>
    public sealed class FactText : SelectableTextBlock
    {
        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(FactText owner) : TextBlockAutomationPeer(owner)
        {
            protected override string? GetNameCore() => AutomationProperties.GetName(Owner) is { Length: > 0 } name ? name : base.GetNameCore();
        }
    }

    /// <summary>A check box that can be read without being changed, see <see cref="Facts"/>.</summary>
    public sealed class FactCheckBox : CheckBox
    {
        private string? _ownHelp;

        protected override Type StyleKeyOverride => typeof(CheckBox);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == Facts.CanChangeProperty)
            {
                var canChange = change.GetNewValue<bool>();
                PseudoClasses.Set(Facts.PseudoClass, canChange == false);
                Facts.Describe(this, canChange, ref _ownHelp);
            }
        }

        protected override void OnClick()
        {
            if (Facts.GetCanChange(this))
            {
                base.OnClick();
                return;
            }

            SayAside.Say(this, "Read-only.");
        }

        protected override void Toggle()
        {
            if (Facts.GetCanChange(this))
            {
                base.Toggle();
            }
        }
    }

    /// <summary>One of several options that can be read without being changed, see <see cref="Facts"/>.</summary>
    public sealed class FactRadioButton : RadioButton
    {
        private string? _ownHelp;

        protected override Type StyleKeyOverride => typeof(RadioButton);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == Facts.CanChangeProperty)
            {
                var canChange = change.GetNewValue<bool>();
                PseudoClasses.Set(Facts.PseudoClass, canChange == false);
                Facts.Describe(this, canChange, ref _ownHelp);
            }
        }

        protected override void OnClick()
        {
            if (Facts.GetCanChange(this))
            {
                base.OnClick();
                return;
            }

            SayAside.Say(this, "Read-only.");
        }

        protected override void Toggle()
        {
            if (Facts.GetCanChange(this))
            {
                base.Toggle();
            }
        }
    }

    /// <summary>A choice that can be read without being changed, see <see cref="Facts"/>.</summary>
    public sealed class FactComboBox : ComboBox
    {
        private string? _ownHelp;

        protected override Type StyleKeyOverride => typeof(ComboBox);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == Facts.CanChangeProperty)
            {
                var canChange = change.GetNewValue<bool>();
                PseudoClasses.Set(Facts.PseudoClass, canChange == false);
                Facts.Describe(this, canChange, ref _ownHelp);
            }
            else if (change.Property == IsDropDownOpenProperty && change.GetNewValue<bool>() && Facts.GetCanChange(this) == false)
            {
                // A screen reader can open the list without a key
                SetCurrentValue(IsDropDownOpenProperty, false);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Facts.GetCanChange(this))
            {
                base.OnKeyDown(e);
            }
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            if (Facts.GetCanChange(this))
            {
                base.OnTextInput(e);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (Facts.GetCanChange(this))
            {
                base.OnPointerPressed(e);
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (Facts.GetCanChange(this))
            {
                base.OnPointerReleased(e);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            if (Facts.GetCanChange(this))
            {
                base.OnPointerWheelChanged(e);
            }
        }
    }
}

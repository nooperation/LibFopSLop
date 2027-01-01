using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Views;

namespace LibFopSLop.Avalonia.Tests;

public sealed class FactsTests
{
    [Fact]
    public void WhatMayNotBeChangedStaysEnabledAndKeepsItsValue()
    {
        var box = new FactCheckBox { IsChecked = true };
        var choice = new FactComboBox { ItemsSource = new[] { "a", "b" }, SelectedIndex = 1 };
        var text = new TextBox { Text = "x" };
        var panel = new StackPanel { Children = { box, choice, text } };
        Facts.SetCanChange(panel, false);

        Assert.True(box.IsEffectivelyEnabled);
        Assert.True(box.Focusable);
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(box.IsChecked);
        Assert.Equal("Read-only", AutomationProperties.GetHelpText(box));
        choice.IsDropDownOpen = true;
        Assert.False(choice.IsDropDownOpen);
        Assert.True(text.IsReadOnly);

        Facts.SetCanChange(panel, true);
        Assert.False(text.IsReadOnly);
        Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(box)));
    }

    [Fact]
    public void AnOptionThatMayNotBeChangedStaysAsItIs()
    {
        var start = new FactRadioButton { GroupName = "step", IsChecked = true };
        var stop = new FactRadioButton { GroupName = "step" };
        var panel = new StackPanel { Children = { start, stop } };
        Facts.SetCanChange(panel, false);
        stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(stop.IsEffectivelyEnabled);
        Assert.False(stop.IsChecked);
        Assert.True(start.IsChecked);
    }

    [Fact]
    public void AnOwnDescriptionIsKept()
    {
        var box = new FactCheckBox();
        AutomationProperties.SetHelpText(box, "Off: general content.");
        Facts.SetCanChange(box, false);
        Assert.Equal("Read-only. Off: general content.", AutomationProperties.GetHelpText(box));
        Facts.SetCanChange(box, true);
        Assert.Equal("Off: general content.", AutomationProperties.GetHelpText(box));
    }

    [Fact]
    public void AValueSaysWhatItIs()
    {
        var text = new FactText { Text = "0, 0, 0" };
        Assert.Equal("0, 0, 0", ControlAutomationPeer.CreatePeerForElement(text).GetName());
        AutomationProperties.SetName(text, "Position: 0, 0, 0");
        Assert.Equal("Position: 0, 0, 0", ControlAutomationPeer.CreatePeerForElement(text).GetName());
    }
}

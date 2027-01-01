using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Tests;

public sealed class PayChoicesTests
{
    private static PayChoices From(int price, params int[] buttons) => PayChoices.FromObject(new ObjectPayPrice(Guid.NewGuid(), price, buttons));

    [Fact]
    public void ThePriceOfAScriptIsOffered()
    {
        var choices = From(123, 10, 20, 300, 5000);

        Assert.Equal([10, 20, 300, 5000], choices.Buttons);
        Assert.Equal(123, choices.Amount);
        Assert.True(choices.CanTypeAmount);
    }

    [Fact]
    public void HiddenPartsStayHidden()
    {
        // PAY_HIDE is -1, PAY_DEFAULT -2
        Assert.False(From(-1, 10).CanTypeAmount);
        Assert.Equal([5], From(-1, -1, 5, -1, -1).Buttons);
        Assert.True(From(-1, -1, -1, -1, -1).IsEmpty);
        Assert.Equal(new PayChoices([], true, 0).Amount, From(-2, 1).Amount);
        Assert.True(From(-2).CanTypeAmount);
    }

    [Fact]
    public void MoreThanFourButtonsAndOddPricesDoNoHarm()
    {
        Assert.Equal([1, 2, 3, 4], From(0, 1, 2, 3, 4, 5, 6).Buttons);
        Assert.Equal(50, From(-50).Amount);
        Assert.Equal(0, From(int.MinValue).Amount);
    }

    [Theory]
    [InlineData(200, 200, false)]
    [InlineData(201, 200, true)]
    [InlineData(1, 0, true)]
    [InlineData(int.MaxValue, PayChoices.NeverConfirm, false)]
    public void LargePaymentsAreConfirmed(int amount, int above, bool expected) =>
        Assert.Equal(expected, PayChoices.NeedsConfirmation(amount, above));

    [Theory]
    [InlineData("50", 270, 50)]
    [InlineData(" 270 ", 270, 270)]
    [InlineData("5", null, 5)]
    public void AnAmountThatCanBePaidIsTaken(string typed, int? balance, int expected)
    {
        Assert.Empty(PayChoices.Problem(typed, balance, out var amount));
        Assert.Equal(expected, amount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1.50")]
    [InlineData("1,000")]
    [InlineData("99999999999")]
    [InlineData("271")]
    public void WhatCannotBePaidIsExplained(string? typed) =>
        Assert.NotEmpty(PayChoices.Problem(typed, 270, out _));
}

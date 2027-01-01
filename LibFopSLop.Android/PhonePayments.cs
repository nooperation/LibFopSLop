using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;

namespace LibFopSLop.Phone;

/// <summary>
/// Paying a resident or an object, and buying an object. Money goes only after a question that names the sum and who gets it,
/// also where the desktop would not ask: a finger slips more easily than a mouse.
/// </summary>
internal sealed class PhonePayments(MainViewModel viewModel, CardStack cards, Action<string> tell)
{
    private const int QuickInRow = 4;
    private const int MostContents = 12;

    // floater_pay.xml, payment_message
    private const int LongestMessage = 127;

    private CancellationTokenSource? _asking;

    public void Attach()
    {
        viewModel.PayRequested += OnPayRequested;
        viewModel.BuyRequested += OnBuyRequested;
    }

    public void Detach()
    {
        viewModel.PayRequested -= OnPayRequested;
        viewModel.BuyRequested -= OnBuyRequested;
        Stop();
    }

    private static string Money(int amount) => $"L${amount.ToString("N0", CultureInfo.CurrentCulture)}";

    private string YouHave() => viewModel.Balance is { } balance ? $"You have {Money(balance)}." : string.Empty;

    private void OnPayRequested(object? sender, MainViewModel.PayRequest request)
    {
        if (request.IsObject)
        {
            _ = PayObjectAsync(request);
            return;
        }

        Begin();
        AskAmount(request, PayChoices.ForResident, new Payee());
    }

    private async Task PayObjectAsync(MainViewModel.PayRequest request)
    {
        var token = Begin();
        Put(new PhoneCard(nameof(PhonePayments), $"Pay {request.TargetName}", "Asking the object for its price\u2026", [new CardChoice("Cancel", Stop)], Stop));
        var owner = new Payee();
        _ = owner.FindAsync(viewModel, request.TargetId, token);
        try
        {
            var choices = await viewModel.GetPayChoicesAsync(request.TargetId, token).ConfigureAwait(true);
            if (token.IsCancellationRequested == false)
            {
                AskAmount(request, choices, owner);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed before the object answered
        }
    }

    private void AskAmount(MainViewModel.PayRequest request, PayChoices choices, Payee owner)
    {
        var title = $"Pay {request.TargetName}";
        if (choices.IsEmpty)
        {
            Put(new PhoneCard(nameof(PhonePayments), title, "This object does not take money now.", [new CardChoice("Close", Stop)], Stop));
            return;
        }

        var amount = PhoneStyle.Box("Amount in L$");
        TextInputOptions.SetContentType(amount, TextInputContentType.Digits);
        amount.MaxLength = 10;
        amount.IsVisible = choices.CanTypeAmount;
        var suggested = request.SuggestedAmount > 0 ? request.SuggestedAmount : choices.Amount;
        amount.Text = suggested > 0 ? suggested.ToString(CultureInfo.InvariantCulture) : string.Empty;
        var message = PhoneStyle.Box("Message (optional)");
        message.MaxLength = LongestMessage;
        // RLV @sendim: the message goes to them like a chat (llfloaterpay.cpp, payment_message)
        message.IsVisible = request.IsObject == false && viewModel.RlvAllowsMessaging(request.TargetId);
        var trouble = PhoneStyle.Text(brush: PhoneStyle.Trouble);
        trouble.IsVisible = false;
        amount.TextChanged += (_, _) => trouble.IsVisible = false;

        // Set before anything in it can be tapped
        PhoneCard? card = null;
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(owner.Line);
        if (choices.Buttons.Count > 0)
        {
            var quick = new UniformGrid { Columns = QuickInRow, ColumnSpacing = 8 };
            foreach (var price in choices.Buttons)
            {
                var button = PhoneStyle.Button(Money(price), () =>
                {
                    amount.Text = price.ToString(CultureInfo.InvariantCulture);
                    if (choices.CanTypeAmount == false)
                    {
                        Continue();
                    }
                });
                button.IsEnabled = viewModel.Balance is not { } balance || price <= balance;
                quick.Children.Add(button);
            }

            extra.Children.Add(quick);
        }

        extra.Children.Add(amount);
        extra.Children.Add(message);
        extra.Children.Add(trouble);
        var answers = new List<CardChoice>();
        if (choices.CanTypeAmount)
        {
            answers.Add(new CardChoice("Continue", Continue, IsMain: true));
        }

        answers.Add(new CardChoice("Cancel", Stop));
        card = new PhoneCard(nameof(PhonePayments), title, choices == PayChoices.Unknown ? $"The object did not tell its price. {YouHave()}" : YouHave(), answers, Stop, extra);
        Put(card);

        // The question takes the place of this card, which must not close it then
        bool Continue()
        {
            var text = message.IsVisible ? message.Text?.Trim() ?? string.Empty : string.Empty;
            var problem = PayChoices.Problem(amount.Text, viewModel.Balance, out var sum);
            if (problem.Length == 0 && Encoding.UTF8.GetByteCount(text) > LongestMessage)
            {
                problem = "The message is too long.";
            }

            trouble.Text = problem;
            trouble.IsVisible = problem.Length > 0;
            if (problem.Length == 0)
            {
                Confirm(request, sum, text, owner.Name, card!);
            }

            return false;
        }
    }

    private void Confirm(MainViewModel.PayRequest request, int amount, string message, string owner, PhoneCard before)
    {
        var lines = new List<string>();
        if (owner.Length > 0)
        {
            lines.Add($"The money goes to its owner, {owner}.");
        }

        if (viewModel.Balance is { } balance)
        {
            lines.Add($"You will have {Money(balance - amount)} left.");
        }

        if (message.Length > 0)
        {
            lines.Add($"Your message: {message}");
        }

        Put(new PhoneCard(nameof(PhonePayments), $"Pay {Money(amount)} to {request.TargetName}?", string.Join('\n', lines),
        [
            new CardChoice($"Pay {Money(amount)}", () =>
            {
                Stop();
                if (viewModel.IsConnected == false)
                {
                    tell("You are not signed in. Nothing was paid.");
                    return;
                }

                // The official viewer names the object in the payment
                _ = viewModel.PayAsync(request, amount, request.IsObject ? request.TargetName : message);
            }, isMain: true),
            new CardChoice("Change", () =>
            {
                Put(before);
                return false;
            }),
            new CardChoice("Cancel", Stop),
        ], Stop));
    }

    private void OnBuyRequested(object? sender, MainViewModel.BuyRequest request) => _ = BuyAsync(request);

    private async Task BuyAsync(MainViewModel.BuyRequest request)
    {
        var token = Begin();
        var title = $"Buy {request.ObjectName}?";
        Put(new PhoneCard(nameof(PhonePayments), title, "Asking for the price\u2026", [new CardChoice("Cancel", Stop)], Stop));
        var sale = await viewModel.GetObjectSaleInfoAsync(request.ObjectId).ConfigureAwait(true);
        if (token.IsCancellationRequested)
        {
            return;
        }

        if (sale is not { SaleType: not ObjectSaleType.NotForSale } info)
        {
            Stop();
            cards.Remove(nameof(PhonePayments));
            if (sale is not null)
            {
                tell($"{request.ObjectName} is not for sale.");
            }

            return;
        }

        var canPay = viewModel.Balance is not { } balance || balance >= info.SalePrice;
        var isFree = info.SalePrice == 0;
        title = isFree ? $"Get {request.ObjectName} for free?" : title;
        var text = new StringBuilder();
        if (isFree == false)
        {
            text.Append($"It costs {Money(info.SalePrice)}. {YouHave()}").Append(canPay ? "\n" : " That is not enough.\n");
        }

        text.Append(BuyRules.WhatIsSold(info.SaleType));
        if (info.SaleType != ObjectSaleType.Contents)
        {
            text.Append($"\nYour permissions on it: {BuyRules.PermissionsText(info.NextOwnerMask)}.");
        }

        var owner = new Payee("Sold by {0}.");
        var contents = PhoneStyle.Text("Looking inside\u2026", PhoneStyle.Quiet, 14);
        var extra = new StackPanel { Spacing = 8 };
        extra.Children.Add(owner.Line);
        extra.Children.Add(contents);
        var answers = new List<CardChoice>();
        if (canPay)
        {
            answers.Add(new CardChoice(isFree ? "Get it for free" : $"Buy for {Money(info.SalePrice)}", () =>
            {
                Stop();
                if (viewModel.IsConnected == false)
                {
                    tell("You are not signed in. Nothing was bought.");
                    return;
                }

                _ = viewModel.BuyObjectAsync(request.ObjectId, request.ObjectName, info.SaleType, info.SalePrice);
            }, isMain: true));
        }

        answers.Add(new CardChoice(canPay ? "Cancel" : "Close", Stop));
        Put(new PhoneCard(nameof(PhonePayments), title, text.ToString(), answers, Stop, extra));
        _ = owner.FindAsync(viewModel, request.ObjectId, token);
        try
        {
            contents.Text = ContentsText(await viewModel.FindBuyContentsAsync(request.ObjectId, token).ConfigureAwait(true));
        }
        catch (OperationCanceledException)
        {
            // Closed before the region answered
        }
    }

    private static string ContentsText(IReadOnlyList<BuyContent>? contents)
    {
        if (contents is null)
        {
            return "The object does not tell what is inside.";
        }

        if (contents.Count == 0)
        {
            return "Nothing inside that you would get.";
        }

        var lines = contents.Take(MostContents).Select(static item => $"\u2022 {item.Name} ({item.Details})");
        var more = contents.Count - MostContents;
        return $"Inside:\n{string.Join('\n', lines)}{(more > 0 ? $"\nand {more:N0} more" : string.Empty)}";
    }

    private void Put(PhoneCard card) => cards.Show(card with { GoesFirst = true });

    private CancellationToken Begin()
    {
        Stop();
        _asking = new CancellationTokenSource();
        return _asking.Token;
    }

    private void Stop()
    {
        _asking?.Cancel();
        _asking?.Dispose();
        _asking = null;
    }

    /// <summary>Who gets the money for an object; the line is there once that is known.</summary>
    private sealed class Payee(string words = "The money goes to its owner, {0}.")
    {
        public TextBlock Line { get; } = Hidden();

        public string Name { get; private set; } = string.Empty;

        public async Task FindAsync(MainViewModel viewModel, Guid objectId, CancellationToken token)
        {
            try
            {
                Name = await viewModel.FindObjectOwnerNameAsync(objectId, token).ConfigureAwait(true);
                Line.Text = string.Format(CultureInfo.CurrentCulture, words, Name);
                Line.IsVisible = Name.Length > 0;
            }
            catch (OperationCanceledException)
            {
                // Closed before there was an answer
            }
        }

        private static TextBlock Hidden()
        {
            var line = PhoneStyle.Text(size: 14);
            line.IsVisible = false;
            return line;
        }
    }
}

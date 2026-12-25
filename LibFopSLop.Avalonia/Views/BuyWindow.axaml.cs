using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Views
{
    /// <param name="AskOwner">Who gets the money; empty when unknown.</param>
    /// <param name="AskContents">What the buyer gets of the contents; null when the object does not tell.</param>
    public sealed record BuyWindowRequest(
        string ObjectName,
        ObjectSaleType SaleType,
        int Price,
        uint NextOwnerMask,
        int? Balance,
        Func<CancellationToken, Task<string>> AskOwner,
        Func<CancellationToken, Task<IReadOnlyList<BuyContent>?>> AskContents);

    /// <summary>
    /// The official buy windows in one (llfloaterbuy.cpp, llfloaterbuycontents.cpp): what is sold, by whom, with which
    /// permissions and contents. Cancel is the default button there too, against buying by accident.
    /// </summary>
    public partial class BuyWindow : Window
    {
        private readonly CancellationTokenSource _closed = new();

        public BuyWindow()
        {
            InitializeComponent();
        }

        public BuyWindow(BuyWindowRequest request)
            : this()
        {
            HeadingText.Text = $"Buy “{request.ObjectName}”?";
            KindText.Text = BuyRules.WhatIsSold(request.SaleType);
            PermissionsText.Text = $"Your permissions on it: {BuyRules.PermissionsText(request.NextOwnerMask)}.";
            PermissionsText.IsVisible = request.SaleType != ObjectSaleType.Contents;
            var price = $"Price: {Money(request.Price)}.";
            var isAffordable = request.Balance is not { } balance || balance >= request.Price;
            PriceText.Text = request.Balance is { } known ? $"{price} You have {Money(known)}{(isAffordable ? string.Empty : ", which is not enough")}." : price;
            BuyButton.IsEnabled = isAffordable;
            Closed += (_, _) => _closed.Cancel();
            Opened += async (_, _) =>
            {
                CancelButton.Focus();
                await Task.WhenAll(ShowOwnerAsync(request.AskOwner), ShowContentsAsync(request.AskContents));
            };
        }

        private static string Money(int amount) => $"L${amount.ToString("N0", CultureInfo.CurrentCulture)}";

        private async Task ShowOwnerAsync(Func<CancellationToken, Task<string>> askOwner)
        {
            try
            {
                var owner = await askOwner(_closed.Token);
                OwnerText.Text = $"Sold by {owner}.";
                OwnerText.IsVisible = owner.Length > 0;
            }
            catch (OperationCanceledException)
            {
                // The window was closed, or no answer came in time
            }
        }

        private async Task ShowContentsAsync(Func<CancellationToken, Task<IReadOnlyList<BuyContent>?>> askContents)
        {
            try
            {
                var contents = await askContents(_closed.Token);
                ContentsStatus.Text = contents switch
                {
                    null => "The object does not tell what is inside.",
                    { Count: 0 } => "Nothing that you would get.",
                    { Count: 1 } => "1 item",
                    _ => $"{contents.Count:N0} items",
                };
                ContentsList.ItemsSource = contents;
                ContentsList.IsVisible = contents is { Count: > 0 };
            }
            catch (OperationCanceledException)
            {
                // The window was closed
            }
        }

        private void OnBuyClick(object? sender, RoutedEventArgs e)
        {
            Close(true);
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Close(false);
        }
    }
}

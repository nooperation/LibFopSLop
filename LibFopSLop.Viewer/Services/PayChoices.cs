using System.Globalization;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// What the pay window offers: the amounts on its buttons, and whether an amount can be typed
    /// (LLFloaterPay::processPayPriceReply, llfloaterpay.cpp:235-300).
    /// </summary>
    public sealed record PayChoices(IReadOnlyList<int> Buttons, bool CanTypeAmount, int Amount)
    {
        /// <summary>PAY_AMOUNT_NOTIFICATION (llfloaterpay.cpp:109).</summary>
        public const int UsualConfirmation = 200;

        /// <summary>For <see cref="NeedsConfirmation"/>: never ask.</summary>
        public const int NeverConfirm = -1;

        private const int MostButtons = 4;
        private const int PriceHide = -1;
        private const int PriceDefault = -2;

        /// <summary>PAY_BUTTON_DEFAULT_0 to _3 (lllslconstants.h:160).</summary>
        public static PayChoices ForResident { get; } = new([1, 5, 10, 20], true, 0);

        /// <summary>For an object that did not answer.</summary>
        public static PayChoices Unknown { get; } = new([], true, 0);

        /// <summary>Nothing can be paid: a script set PAY_HIDE for the amount and for every button.</summary>
        public bool IsEmpty => CanTypeAmount == false && Buttons.Count == 0;

        public static PayChoices FromObject(ObjectPayPrice price)
        {
            ArgumentNullException.ThrowIfNull(price);
            var amount = price.DefaultPayPrice is PriceHide or PriceDefault or int.MinValue ? 0 : Math.Abs(price.DefaultPayPrice);
            return new PayChoices([.. price.PayButtons.Take(MostButtons).Where(static button => button > 0)], price.DefaultPayPrice != PriceHide, amount);
        }

        /// <summary>What is wrong with a typed amount; empty when it can be paid. An unknown balance is left to the grid.</summary>
        public static string Problem(string? typed, int? balance, out int amount)
        {
            if (int.TryParse(typed?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out amount) == false || amount <= 0)
            {
                return "Enter a whole number of L$, greater than zero.";
            }

            return balance is { } known && amount > known ? $"You do not have L${amount.ToString("N0", CultureInfo.CurrentCulture)}." : string.Empty;
        }

        public static bool NeedsConfirmation(int amount, int above) => above >= 0 && amount > above;
    }
}

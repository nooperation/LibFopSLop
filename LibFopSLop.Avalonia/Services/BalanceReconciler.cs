namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds the balance changes that came without a payment, such as the fee of an upload: the grid only sends the new
    /// balance then. A payment and the balance it leads to can come in either order, so what is left is taken after a pause.
    /// </summary>
    public sealed class BalanceReconciler
    {
        public static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);
        private readonly HashSet<Guid> _seen = [];
        private DateTimeOffset _last;
        private bool _balanceChanged;

        /// <summary>What the balance changed by, less the payments that were reported.</summary>
        public int Unexplained { get; private set; }

        public void BalanceChanged(int change, DateTimeOffset now)
        {
            Unexplained += change;
            _balanceChanged = true;
            _last = now;
        }

        /// <summary><paramref name="amount"/> is negative when the user paid. A transaction reported again counts once.</summary>
        public void PaymentReported(Guid transactionId, int amount, DateTimeOffset now)
        {
            if (transactionId != Guid.Empty && _seen.Add(transactionId) == false)
            {
                return;
            }

            if (Unexplained == 0 && now - _last >= Pause)
            {
                _balanceChanged = false; // That change belonged to something else
            }

            Unexplained -= amount;
            _last = now;
        }

        /// <summary>The change nothing explains, once nothing has come for a while; otherwise 0.</summary>
        public int Take(DateTimeOffset now)
        {
            if (Unexplained == 0 || now - _last < Pause)
            {
                return 0;
            }

            // A payment told of again after signing in is in the first balance already, so there is nothing left to explain
            var change = _balanceChanged ? Unexplained : 0;
            Unexplained = 0;
            _balanceChanged = false;
            return change;
        }

        public void Clear()
        {
            Unexplained = 0;
            _balanceChanged = false;
            _seen.Clear();
        }
    }
}

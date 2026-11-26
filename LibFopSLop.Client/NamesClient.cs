using System.Text;

namespace LibFopSLop.Client
{
    public sealed class NamesClient
    {
        private readonly SecondLifeClient _client;

        internal NamesClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Waits for a valid event queue batch and looks up the connected account's current name.</summary>
        public Task<DisplayNameSessionInfo> GetOwnAsync(CancellationToken cancellationToken = default)
        {
            return DisplayNameSession().GetOwnDisplayNameAsync(cancellationToken);
        }

        /// <summary>Submits at most one name change per circuit and waits for the simulator's separate reply.</summary>
        public Task<DisplayNameChangeResult> SetOwnAsync(string newName, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(newName);
            if (newName != newName.Trim() || newName.EnumerateRunes().Count() > 31 || newName.Any(char.IsControl))
            {
                throw new ArgumentException("Use 1 to 31 characters without surrounding whitespace or control characters.", nameof(newName));
            }

            return DisplayNameSession().SetDisplayNameAsync(newName, cancellationToken);
        }

        private ClientSession DisplayNameSession()
        {
            if (!_client.DisplayNamesEnabled)
            {
                throw new InvalidOperationException("Display names are not enabled.");
            }

            return GetConnectedSession();
        }
    }
}

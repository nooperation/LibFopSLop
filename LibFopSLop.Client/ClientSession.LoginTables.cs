using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>The login response's event_categories table; empty if the grid omitted it.</summary>
        public IReadOnlyList<LoginEventCategory> GetLoginEventCategories()
        {
            return _login?.EventCategories ?? Array.Empty<LoginEventCategory>();
        }

        /// <summary>The login response's event_notifications rows used to seed the event notifier.</summary>
        public IReadOnlyList<LoginEventNotification> GetLoginEventNotifications()
        {
            return _login?.EventNotifications ?? Array.Empty<LoginEventNotification>();
        }

        /// <summary>The login response's classified_categories table.</summary>
        public IReadOnlyList<LoginClassifiedCategory> GetLoginClassifiedCategories()
        {
            return _login?.ClassifiedCategories ?? Array.Empty<LoginClassifiedCategory>();
        }
    }
}

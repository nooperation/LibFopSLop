using System.Net;

namespace LibFopSLop.Protocol.Http
{
    /// <summary>Login credentials for the initial UDP circuit, not proof of region entry.</summary>
    public sealed class LoginData
    {
        public LoginData(Guid agent, Guid session, uint circuitCode, IPEndPoint simulator, ulong regionHandle, Uri seed)
        {
            ArgumentNullException.ThrowIfNull(simulator);
            ArgumentNullException.ThrowIfNull(seed);

            Agent = agent;
            Session = session;
            CircuitCode = circuitCode;
            Simulator = simulator;
            RegionHandle = regionHandle;
            Seed = seed;
        }

        public Guid Agent { get; }
        public Guid Session { get; }
        public uint CircuitCode { get; }
        public IPEndPoint Simulator { get; }
        public ulong RegionHandle { get; }
        public Uri Seed { get; }

        /// <summary>Stands for the answered multi-factor challenge at later logins, for 30 days; empty when none was needed.</summary>
        public string MultifactorHash { get; init; } = string.Empty;

        /// <summary>
        /// How far the clock of the grid is ahead of this computer's (seconds_since_epoch, gUTCOffset at llstartup.cpp:4021-4036); null when it
        /// did not say.
        /// </summary>
        public TimeSpan? ClockOffset { get; init; }

        /// <summary>
        /// The login response's secure_session_id (gAgent's secure session). Legacy asset uploads derive their asset id from
        /// it (LLTransactionID::makeAssetID(gAgent.getSecureSessionID()), llviewerassetstorage.cpp:151); empty when absent.
        /// </summary>
        public Guid SecureSession { get; init; }

        /// <summary>
        /// The login response's agent_appearance_service base URL. Server-baked avatar textures are fetched from
        /// <c>&lt;base&gt;/texture/&lt;avatar&gt;/&lt;part&gt;/&lt;texture&gt;</c>; null when the login omitted it.
        /// </summary>
        public Uri? AppearanceService { get; init; }

        /// <summary>Diagnostic classification of agent_appearance_service: absent, empty, invalid, valid, or a scheme.</summary>
        public string AppearanceServiceStatus { get; init; } = "absent";

        /// <summary>The appearance service host when the login supplied a parseable URL; no path or query.</summary>
        public string? AppearanceServiceHost { get; init; }

        /// <summary>The top-level login response field names, used by diagnostics to explain capability gaps.</summary>
        public IReadOnlyList<string> ResponseFields { get; init; } = Array.Empty<string>();

        public LoginInventory? Inventory { get; init; }
        public LoginInventory? Library { get; init; }

        /// <summary>
        /// The login response's inventory-lib-owner agent_id. The viewer uses it to load the Library skeleton and to
        /// address FetchLib2/FetchLibDescendents2 requests (llstartup.cpp:2010-2022).
        /// </summary>
        public Guid LibraryOwnerId { get; init; }
        public ViewerBenefits? Benefits { get; init; }

        /// <summary>
        /// The login response's active gesture rows (item_id and asset_id), requested with the "gestures" option.
        /// The viewer seeds its active gesture map from these (llstartup.cpp:2360-2390).
        /// </summary>
        public IReadOnlyList<LoginGesture>? Gestures { get; init; }

        /// <summary>The login response's event_categories table, requested like the viewer's login options.</summary>
        public IReadOnlyList<LoginEventCategory>? EventCategories { get; init; }

        /// <summary>The login response's event_notifications rows that seed the event notifier (llstartup.cpp:2191-2194).</summary>
        public IReadOnlyList<LoginEventNotification>? EventNotifications { get; init; }

        /// <summary>The login response's classified_categories table used by classified filters (llclassifiedinfo.cpp:35-50).</summary>
        public IReadOnlyList<LoginClassifiedCategory>? ClassifiedCategories { get; init; }

        /// <summary>The login response's buddy-list rows, requested with the "buddy-list" option.</summary>
        public IReadOnlyList<LoginBuddy>? Buddies { get; init; }

        /// <summary>The login response's agent_access_max ("A", "M", "PG" or empty): the actual content access.</summary>
        public string AgentAccessMax { get; init; } = string.Empty;

        /// <summary>The login response's agent_region_access, the resident's preferred maturity ("A", "M", "PG").</summary>
        public string AgentRegionAccess { get; init; } = string.Empty;

        public override string ToString()
        {
            return nameof(LoginData);
        }
    }

    public sealed record LoginInventory(Guid RootId, IReadOnlyList<LoginInventoryFolder> Folders);

    /// <summary>One active gesture row from the login response.</summary>
    public sealed record LoginGesture(Guid ItemId, Guid AssetId);

    /// <summary>One event category row from the login response.</summary>
    public sealed record LoginEventCategory(int CategoryId, string Name);

    /// <summary>One event notification row from the login response; the date is the server's display string.</summary>
    public sealed record LoginEventNotification(uint EventId, string EventName, string EventDate, uint EventDateUt);

    /// <summary>One classified category row from the login response.</summary>
    public sealed record LoginClassifiedCategory(int CategoryId, string Name);

    public sealed record LoginInventoryFolder(Guid Id, Guid ParentId, string Name, int PreferredType, int Version);

    /// <summary>One login buddy-list row: rights given to the friend and rights received from the friend.</summary>
    public sealed record LoginBuddy(Guid AgentId, uint RightsHas, uint RightsGiven);
}

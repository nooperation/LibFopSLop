using System.Collections.Generic;

namespace LibFopSLop.Rlv
{
    internal interface IBlacklistProvider
    {
        IReadOnlyCollection<string> GetBlacklist();
    }
}

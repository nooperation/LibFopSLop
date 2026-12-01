using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>The simulator's object interest-list mode (llviewerregion.h:58-59).</summary>
    public enum InterestListMode
    {
        /// <summary>Normal interest list: only nearby objects are streamed.</summary>
        Default,
        /// <summary>Full-region streaming used by 360 captures.</summary>
        Full360,
    }

    internal sealed partial class ClientSession
    {
        private readonly Lock _interestListGate = new();
        private string _interestListMode = "default";

        /// <summary>
        /// LLViewerRegion::setInterestListMode (llviewerregion.cpp:3619-3654): posts {"mode": "default"|"360"} to the
        /// InterestList capability, skipping the request when the cached mode is unchanged. The initial mode is
        /// "default", so setting Default first sends nothing.
        /// </summary>
        internal async Task SetInterestListModeAsync(InterestListMode mode, CancellationToken token)
        {
            var wireMode = mode switch
            {
                InterestListMode.Default => "default",
                InterestListMode.Full360 => "360",
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown interest-list mode."),
            };

            lock (_interestListGate)
            {
                if (string.Equals(_interestListMode, wireMode, StringComparison.Ordinal) == true)
                {
                    return;
                }

                _interestListMode = wireMode;
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(
                new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                {
                    ["mode"] = new LlsdXml.Scalar<string>(wireMode),
                })));
            await SendCapabilityAsync("InterestList", HttpMethod.Post, token, body, LlsdXml.MediaType, null)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// LLViewerRegion::resetInterestList (llviewerregion.cpp:3656-3667): sends DELETE to the InterestList
        /// capability. The viewer leaves its cached mode untouched, so a later set to the same mode stays skipped.
        /// </summary>
        internal Task ResetInterestListAsync(CancellationToken token)
        {
            return SendCapabilityAsync("InterestList", HttpMethod.Delete, token, null, null, null);
        }
    }
}

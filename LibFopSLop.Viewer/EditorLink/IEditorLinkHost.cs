using System.Text.Json.Nodes;

namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>What the viewer does for a program connected to <see cref="EditorLinkServer"/>.</summary>
    internal interface IEditorLinkHost
    {
        /// <summary>session.handshake, without the challenge.</summary>
        JsonObject DescribeSession();

        /// <summary>
        /// Runs a request and returns its result; throws <see cref="EditorLinkException"/> for one that is refused.
        /// </summary>
        Task<JsonNode?> CallAsync(int connectionId, string method, JsonObject parameters, CancellationToken token);

        void Connected(int connectionId, string program);

        void Disconnected(int connectionId);
    }
}

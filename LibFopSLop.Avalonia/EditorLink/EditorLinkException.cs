namespace LibFopSLop.Avalonia.EditorLink
{
    /// <summary>A request that is answered with an error (LLJSONRPCConnection::RPCError, lljsonrpcws.h:124-142).</summary>
    internal sealed class EditorLinkException : Exception
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int Unauthorized = -32002;
        public const int Forbidden = -32003;
        public const int RateLimited = -32004;

        public EditorLinkException(int code, string message) : base(message)
        {
            Code = code;
        }

        public int Code { get; }
    }
}

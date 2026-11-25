namespace LibFopSLop.Protocol.Http
{
    public enum GridErrorCode
    {
        InvalidCredentials,
        InvalidStart,
        TransportFailure,
        HttpFailure,
        RedirectNotSupported,
        LoginRejected,
        MfaRequired,
        TermsRequired,
        CriticalMessageRequired,
        UpdateRequired,
        LoginContinuationNotSupported,
        LoginFault,
        InvalidLoginResponse,
        InvalidSeedEndpoint,
        InvalidSeedResponse,
        SeedRejected,
    }

    /// <summary>A grid failure with no remote text, credentials, capability URLs, or inner exception.</summary>
    public sealed class GridException : Exception
    {
        internal GridException(GridErrorCode code) : base(GetMessage(code))
        {
            Code = code;
        }

        public GridErrorCode Code { get; }

        private static string GetMessage(GridErrorCode code)
        {
            return code switch
            {
                GridErrorCode.InvalidCredentials => "Enter a username and password in the supported format.",
                GridErrorCode.InvalidStart => "Use last, home, a region name, or Region/X/Y[/Z].",
                GridErrorCode.TransportFailure => "The grid HTTP exchange failed or timed out.",
                GridErrorCode.HttpFailure => "The grid returned an unsuccessful HTTP status.",
                GridErrorCode.RedirectNotSupported => "Grid HTTP redirects are not supported.",
                GridErrorCode.LoginRejected => "The grid rejected the login.",
                GridErrorCode.MfaRequired => "The grid requires multifactor authentication; this client does not support it.",
                GridErrorCode.TermsRequired => "The grid requires acceptance of its terms; this client cannot accept them.",
                GridErrorCode.CriticalMessageRequired => "The grid requires acknowledgment of a critical message.",
                GridErrorCode.UpdateRequired => "The grid requires a viewer update.",
                GridErrorCode.LoginContinuationNotSupported => "The grid requested an unsupported login continuation.",
                GridErrorCode.LoginFault => "The login service returned an XML-RPC fault.",
                GridErrorCode.InvalidLoginResponse => "The grid returned an invalid login response.",
                GridErrorCode.InvalidSeedEndpoint => "The grid seed endpoint is not a valid HTTPS capability URL.",
                GridErrorCode.InvalidSeedResponse => "The grid returned an invalid seed capability response.",
                GridErrorCode.SeedRejected => "The grid rejected the seed capability request.",
                _ => "The grid request failed.",
            };
        }
    }
}
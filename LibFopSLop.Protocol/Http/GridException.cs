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
        SeedResponseNotLlsd,
        SeedResponseNotMap,
        SeedResponseInvalidKey,
        SeedResponseMissingValue,
        SeedResponseUnexpectedValue,
        InvalidCapabilityResponse,
        CapabilityNotGranted,
        InvalidUploadEndpoint,
        UploadChargeNotAllowed,
        ResidentSearchRejected,
        ObjectPhysicsRequestRejected,
        ObjectCostRequestRejected,
        ObjectMediaRejected,
        /// <summary>The SOCKS proxy could not be used; <see cref="GridException.ServerMessage"/> says why.</summary>
        ProxyFailure,
    }

    /// <summary>
    /// A grid failure with no credentials, capability URLs, or inner exception. <see cref="Exception.Message"/> stays
    /// generic; upload failures additionally expose the server's untrusted <c>message</c>/<c>label</c> fields explicitly.
    /// </summary>
    public sealed class GridException : Exception
    {
        internal GridException(GridErrorCode code, int? httpStatus = null, HttpRequestError? requestError = null) : base(GetMessage(code))
        {
            Code = code;
            HttpStatus = httpStatus;
            RequestError = requestError;
        }

        public GridErrorCode Code { get; }
        public int? HttpStatus { get; }
        public HttpRequestError? RequestError { get; }

        /// <summary>Why the server's certificate was refused, when that was the trouble. Nothing was sent then.</summary>
        public CertificateFault CertificateFault { get; init; }

        /// <summary>The network or the server was in trouble: the same request may work later. A refusal is not passing.</summary>
        public bool IsPassing => Code == GridErrorCode.TransportFailure || HttpStatus is >= 499 and <= 599;

        /// <summary>The server's untrusted error text or <c>message</c> field from a failed request, when supplied.</summary>
        public string? ServerMessage { get; init; }

        /// <summary>The <c>reason</c> of a refused login: <c>key</c> for a wrong name or password, <c>presence</c> while the
        /// grid still thinks the avatar is there. The text for the user is <see cref="ServerMessage"/>.</summary>
        public string? LoginReason { get; init; }

        /// <summary>The <c>mfa_hash</c> of a login that answered the multi-factor challenge but failed for another reason.</summary>
        public string? MultifactorHash { get; init; }

        /// <summary>The server's untrusted <c>label</c> field from a failed inventory upload, when supplied.</summary>
        public string? ServerLabel { get; init; }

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
                GridErrorCode.MfaRequired => "The grid asks for the code of an authenticator app.",
                GridErrorCode.TermsRequired => "The grid requires acceptance of its terms.",
                GridErrorCode.CriticalMessageRequired => "The grid requires acknowledgment of a critical message.",
                GridErrorCode.UpdateRequired => "The grid requires a viewer update.",
                GridErrorCode.LoginContinuationNotSupported => "The grid requested an unsupported login continuation.",
                GridErrorCode.LoginFault => "The login service returned an XML-RPC fault.",
                GridErrorCode.InvalidLoginResponse => "The grid returned an invalid login response.",
                GridErrorCode.InvalidSeedEndpoint => "The grid seed endpoint is not a valid HTTPS capability URL.",
                GridErrorCode.InvalidSeedResponse => "The grid returned an invalid seed capability response.",
                GridErrorCode.SeedRejected => "The grid rejected the seed capability request.",
                GridErrorCode.SeedResponseNotLlsd => "The seed response has no LLSD XML envelope.",
                GridErrorCode.SeedResponseNotMap => "The seed response does not contain a single LLSD map.",
                GridErrorCode.SeedResponseInvalidKey => "The seed response contains an invalid or duplicate map key.",
                GridErrorCode.SeedResponseMissingValue => "The seed response is missing a map value.",
                GridErrorCode.SeedResponseUnexpectedValue => "The seed response contains an invalid or excessively nested LLSD value.",
                GridErrorCode.InvalidUploadEndpoint => "The upload endpoint is not a valid HTTPS endpoint on the granted capability origin.",
                GridErrorCode.UploadChargeNotAllowed => "Paid uploads are not authorized by this client.",
                GridErrorCode.ObjectPhysicsRequestRejected => "The simulator rejected the object physics query.",
                GridErrorCode.ObjectCostRequestRejected => "The simulator rejected the object cost query.",
                GridErrorCode.ResidentSearchRejected => "The resident search service rejected the query.",
                GridErrorCode.ObjectMediaRejected => "The region media service rejected the request.",
                GridErrorCode.ProxyFailure => "The proxy could not be used.",
                _ => "The grid request failed.",
            };
        }
    }
}

namespace LibFopSLop.Protocol.Http
{
    /// <summary>
    /// What a user has answered to the grid's questions at sign-in: LLLoginInstance's token, mfa_hash, agree_to_tos and
    /// read_critical (lllogininstance.cpp:209-273,451-515). The hash stands for an answered multi-factor challenge for
    /// 30 days; store it like a password.
    /// </summary>
    public sealed class LoginAnswers
    {
        public static LoginAnswers None { get; } = new();

        /// <summary>The code of the user's authenticator app; empty unless the grid has just asked for it.</summary>
        public string Token { get; init; } = string.Empty;

        /// <summary>The <c>mfa_hash</c> of an earlier sign-in.</summary>
        public string MultifactorHash { get; init; } = string.Empty;

        public bool AgreesToTerms { get; init; }

        public bool HasReadCriticalMessage { get; init; }
    }
}

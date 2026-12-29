using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What the grid asks before it lets the user in.</summary>
    /// <param name="Kind">The code of an authenticator app, new terms of service, or a message to read.</param>
    /// <param name="Message">The grid's text; empty when it sent none.</param>
    public sealed record SignInQuestion(GridErrorCode Kind, string Message);

    /// <summary>The user's answer: agreement, or a code and whether to skip the question for 30 days.</summary>
    public sealed record SignInAnswer(string Token = "", bool RemembersComputer = false);

    /// <summary>
    /// Signing in with the questions the grid may ask in between: ask, and send the same sign-in again with the answer
    /// (LLLoginInstance::handleLoginFailure, handleTOSResponse and handleMFAChallenge, lllogininstance.cpp:310-575).
    /// </summary>
    public static class SignInDialogue
    {
        // Each question once, and a mistyped code or two; the grid ends it with a refusal long before
        private const int MaximumQuestions = 8;

        public static bool IsQuestion(GridErrorCode code)
        {
            return code is GridErrorCode.MfaRequired or GridErrorCode.TermsRequired or GridErrorCode.CriticalMessageRequired;
        }

        /// <summary>
        /// Runs <paramref name="connect"/> until it succeeds and returns whether the user wants this computer remembered;
        /// null when no code was asked for. <paramref name="ask"/> returns null when the user gives up.
        /// </summary>
        /// <exception cref="OperationCanceledException">The user gave up.</exception>
        public static async Task<bool?> RunAsync(string multifactorHash, Func<LoginAnswers, Task> connect, Func<SignInQuestion, Task<SignInAnswer?>> ask)
        {
            ArgumentNullException.ThrowIfNull(connect);
            ArgumentNullException.ThrowIfNull(ask);
            var answers = new LoginAnswers { MultifactorHash = multifactorHash };
            bool? remembers = null;
            for (var questions = 0; ; questions++)
            {
                GridException failure;
                try
                {
                    await connect(answers).ConfigureAwait(true);
                    return remembers;
                }
                catch (ConnectionException exception) when (questions < MaximumQuestions
                    && exception.InnerException is GridException grid && IsQuestion(grid.Code))
                {
                    failure = grid;
                }

                var answer = await ask(new SignInQuestion(failure.Code, failure.ServerMessage ?? string.Empty)).ConfigureAwait(true)
                    ?? throw new OperationCanceledException();
                if (failure.Code == GridErrorCode.MfaRequired)
                {
                    remembers = answer.RemembersComputer;
                }

                answers = new LoginAnswers
                {
                    // A code is good for one attempt. After the terms it has run out, and the grid asks for a new one (SL-18511)
                    // unless it already gave the hash
                    Token = answer.Token,
                    MultifactorHash = failure.MultifactorHash ?? answers.MultifactorHash,
                    AgreesToTerms = answers.AgreesToTerms || failure.Code == GridErrorCode.TermsRequired,
                    HasReadCriticalMessage = answers.HasReadCriticalMessage || failure.Code == GridErrorCode.CriticalMessageRequired,
                };
            }
        }
    }
}

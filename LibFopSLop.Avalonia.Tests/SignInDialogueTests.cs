using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.ViewModels;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class SignInDialogueTests
    {
        private static ConnectionException Refusal(GridErrorCode code, string? hash = null, string? reason = null, string? message = null)
        {
            return new ConnectionException(ConnectionStage.Authenticating, code.ToString(),
                new GridException(code) { MultifactorHash = hash, LoginReason = reason, ServerMessage = message });
        }

        [Fact]
        public async Task EveryQuestionIsAnsweredInTheNextAttempt()
        {
            var refusals = new Queue<ConnectionException>([
                Refusal(GridErrorCode.MfaRequired, message: "Enter a token"),
                Refusal(GridErrorCode.TermsRequired, hash: "new-hash"),
                Refusal(GridErrorCode.CriticalMessageRequired),
            ]);
            var sent = new List<LoginAnswers>();
            var asked = new List<SignInQuestion>();
            var remembers = await SignInDialogue.RunAsync("old-hash", answers =>
            {
                sent.Add(answers);
                return refusals.TryDequeue(out var refusal) ? Task.FromException(refusal) : Task.CompletedTask;
            }, question =>
            {
                asked.Add(question);
                return Task.FromResult<SignInAnswer?>(question.Kind == GridErrorCode.MfaRequired ? new SignInAnswer("123456", RemembersComputer: true) : new SignInAnswer());
            });

            Assert.True(remembers);
            Assert.Equal("Enter a token", asked[0].Message);
            Assert.Equal(
                [("", "old-hash", false, false), ("123456", "old-hash", false, false), ("", "new-hash", true, false), ("", "new-hash", true, true)],
                sent.Select(answers => (answers.Token, answers.MultifactorHash, answers.AgreesToTerms, answers.HasReadCriticalMessage)));
        }

        [Fact]
        public async Task GivingUpCancelsAndARefusalIsNotAQuestion()
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => SignInDialogue.RunAsync(string.Empty,
                _ => Task.FromException(Refusal(GridErrorCode.TermsRequired)), _ => Task.FromResult<SignInAnswer?>(null)));

            var failure = await Assert.ThrowsAsync<ConnectionException>(() => SignInDialogue.RunAsync(string.Empty,
                _ => Task.FromException(Refusal(GridErrorCode.LoginRejected, reason: "key", message: "Wrong password.")),
                _ => throw new InvalidOperationException("Nothing to ask.")));
            Assert.Equal("Wrong password.", ErrorText.Describe(failure));
            Assert.False(MainViewModel.MayReconnectAfter(failure));
            Assert.True(MainViewModel.MayReconnectAfter(Refusal(GridErrorCode.LoginRejected, reason: "presence")));
            Assert.False(MainViewModel.MayReconnectAfter(Refusal(GridErrorCode.MfaRequired)));
        }
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>
    /// A question of the grid at sign-in: PromptMFATokenWithSave (notifications.xml:12622), message_tos and message_critical
    /// (llfloatertos.cpp). The terms open in the web browser, as there is none in the viewer.
    /// </summary>
    public partial class SignInQuestionWindow : Window
    {
        private static readonly Uri s_terms = new("https://secondlife.com/app/tos/");
        private readonly GridErrorCode _kind;

        public SignInQuestionWindow()
        {
            InitializeComponent();
        }

        public SignInQuestionWindow(SignInQuestion question, bool canRemember)
            : this()
        {
            _kind = question.Kind;
            HeadingText.Text = _kind switch
            {
                GridErrorCode.MfaRequired => "Enter the code from your authenticator app",
                GridErrorCode.TermsRequired => "Second Life has new terms",
                _ => "A message from Second Life",
            };
            MessageText.Text = question.Message;
            MessageText.IsVisible = question.Message.Length > 0;
            TokenBox.IsVisible = _kind == GridErrorCode.MfaRequired;
            RememberBox.IsVisible = _kind == GridErrorCode.MfaRequired && canRemember;
            TermsButton.IsVisible = _kind == GridErrorCode.TermsRequired;
            AgreeBox.IsVisible = _kind == GridErrorCode.TermsRequired;
            RefreshContinue();
            // "Continue" cannot have the focus before the box is ticked
            Control first = TokenBox.IsVisible ? TokenBox : TermsButton.IsVisible ? TermsButton : ContinueButton;
            SpokenQuestion.Explain(first, question.Message);
            Opened += (_, _) => first.Focus();
        }

        private void OnAnswerChanged(object? sender, RoutedEventArgs e) => RefreshContinue();

        private void RefreshContinue()
        {
            ContinueButton.IsEnabled = _kind switch
            {
                GridErrorCode.MfaRequired => EnteredToken().Length > 0,
                GridErrorCode.TermsRequired => AgreeBox.IsChecked == true,
                _ => true,
            };
        }

        /// <summary>The code without the spaces some apps show in it (SL-17034).</summary>
        private string EnteredToken() => string.Concat((TokenBox.Text ?? string.Empty).Where(static character => char.IsWhiteSpace(character) == false));

        private async void OnTermsClick(object? sender, RoutedEventArgs e)
        {
            await Launcher.LaunchUriAsync(s_terms);
        }

        private void OnContinueClick(object? sender, RoutedEventArgs e)
        {
            Close(new SignInAnswer(_kind == GridErrorCode.MfaRequired ? EnteredToken() : string.Empty, RememberBox.IsVisible && RememberBox.IsChecked == true));
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
    }
}

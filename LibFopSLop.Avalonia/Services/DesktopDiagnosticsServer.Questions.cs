using System.Text.Json;
using Avalonia.Controls;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The <c>sampleQuestion</c> action. It runs on the UI thread.</summary>
    public sealed partial class DesktopDiagnosticsServer
    {
        /// <summary>Opens a question with made-up contents, which otherwise only the grid or somebody else can bring about. Its answer goes nowhere.</summary>
        private object ShowSampleQuestion(JsonElement root)
        {
            var main = GetUiTopLevel() as MainWindow ?? throw new InvalidOperationException("The main window is not available.");
            var kind = ReadString(root, "kind", string.Empty);
            Window window = kind switch
            {
                "pay" => new PayWindow(new PayWindowRequest("Diagnostics Resident", 57, 0, 1000)),
                "payObject" => new PayWindow(new PayWindowRequest("Diagnostics object", 57, 0, 1000,
                    AskOwner: static _ => Task.FromResult("Diagnostics Resident"),
                    AskPrices: static async cancel =>
                    {
                        await Task.Delay(1000, cancel);
                        return PayChoices.ForResident;
                    })),
                "code" => new SignInQuestionWindow(new SignInQuestion(GridErrorCode.MfaRequired, "Enter the code of this sample question."), canRemember: true),
                "terms" => new SignInQuestionWindow(new SignInQuestion(GridErrorCode.TermsRequired, "Read and agree to the terms of this sample question."), canRemember: false),
                "disconnected" => new DisconnectedWindow(_viewModel, "This is a sample. Nothing was disconnected."),
                "permission" => new ScriptPermissionWindow(_viewModel, new ScriptPermissionRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Diagnostics object", "Diagnostics Resident",
                    ScriptPermissions.TriggerAnimation | ScriptPermissions.TakeControls, Guid.Empty, DateTimeOffset.UtcNow.AddMinutes(5))),
                _ => throw new InvalidOperationException("kind must be pay, payObject, code, terms, disconnected or permission."),
            };
            if (ReadFlag(root, "dialog"))
            {
                _ = window.ShowDialog(main);
            }
            else
            {
                window.Show(main);
            }

            return new { kind, type = window.GetType().Name };
        }
    }
}

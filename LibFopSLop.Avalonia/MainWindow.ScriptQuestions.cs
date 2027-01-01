using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.Views;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia;

/// <summary>The windows of scripts that ask for permissions: one at a time for other people's objects.</summary>
public partial class MainWindow
{
    // Long enough that a double click on the closing window does not hit the next one
    private static readonly TimeSpan s_nextQuestionDelay = TimeSpan.FromMilliseconds(600);

    private readonly Dictionary<Guid, ScriptPermissionWindow> _scriptPermissionWindows = [];
    private readonly ScriptQuestionQueue _scriptQuestions = new();

    private void OnScriptPermissionReceived(object? sender, ScriptPermissionRequest request)
    {
        if (_viewModel is null)
        {
            return;
        }

        var shown = _scriptQuestions.Add(request, ScriptPermissionText.IsOneOf(request.OwnerName, _viewModel.SelfName, _viewModel.SelfUsername));
        DiagnosticsHub.Record("script-question", shown ? "Question shown." : "Question waits.", new { request.Id, request.ObjectName, waiting = _scriptQuestions.WaitingCount });
        if (shown)
        {
            ShowScriptQuestion(request);
        }

        TellWaitingScriptQuestions();
    }

    private void OnScriptPermissionClosed(object? sender, Guid requestId)
    {
        if (_scriptPermissionWindows.Remove(requestId, out var window))
        {
            window.CloseBecauseClosedOnServer();
        }

        ForgetScriptQuestion(requestId);
    }

    private void ShowScriptQuestion(ScriptPermissionRequest request)
    {
        var window = new ScriptPermissionWindow(_viewModel!, request);
        _scriptPermissionWindows[request.Id] = window;
        window.Closed += (_, _) =>
        {
            _scriptPermissionWindows.Remove(request.Id);
            ForgetScriptQuestion(request.Id);
        };
        window.ShowAllRequested += (_, _) =>
        {
            foreach (var waiting in _scriptQuestions.TakeAll(toShow: true))
            {
                ShowScriptQuestion(waiting);
            }

            TellWaitingScriptQuestions();
        };
        window.DenyAllRequested += (_, _) =>
        {
            DenyWaitingScriptQuestions();
            window.Close();
        };
        Interruption.Show(window, this, _viewModel?.Announcer, $"A question for permissions from \"{request.ObjectName}\"");
    }

    private void ForgetScriptQuestion(Guid requestId)
    {
        _scriptQuestions.Remove(requestId);
        TellWaitingScriptQuestions();
        if (_scriptQuestions.WaitingCount > 0)
        {
            DispatcherTimer.RunOnce(ShowNextScriptQuestion, s_nextQuestionDelay);
        }
    }

    private void ShowNextScriptQuestion()
    {
        while (_viewModel is not null && _scriptQuestions.TakeNext() is { } next)
        {
            if (_viewModel.TryGetPendingScriptPermission(next.Id, out _) && next.ExpiresAt > TrueTime.UtcNow)
            {
                ShowScriptQuestion(next);
            }
            else
            {
                _scriptQuestions.Remove(next.Id);
            }
        }

        TellWaitingScriptQuestions();
    }

    /// <returns>How many were denied.</returns>
    private int DenyWaitingScriptQuestions()
    {
        var waiting = _scriptQuestions.TakeAll(toShow: false);
        foreach (var request in waiting)
        {
            _ = _viewModel?.AnswerScriptPermissionsAsync(request, ScriptPermissions.None);
        }

        return waiting.Count;
    }

    private void TellWaitingScriptQuestions()
    {
        foreach (var window in _scriptPermissionWindows.Values)
        {
            window.SetWaiting(_scriptQuestions.WaitingCount);
        }
    }
}

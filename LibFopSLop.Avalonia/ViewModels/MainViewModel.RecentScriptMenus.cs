using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Opening a script menu again that was answered, closed by mistake or ran out.</summary>
    public sealed partial class MainViewModel
    {
        private readonly RecentScriptMenus _recentScriptMenus = new();

        public IReadOnlyList<ScriptDialogRequest> RecentScriptMenuList => _recentScriptMenus.Menus;

        public async Task ReopenScriptMenuAsync(ScriptDialogRequest request)
        {
            if (_session.Client is not { } client)
            {
                return;
            }

            try
            {
                var again = await client.Scripts.ReopenDialogAsync(request, _sessionLifetime.Token).ConfigureAwait(true);
                PruneExpiredScriptPrompts();
                _pendingScriptDialogs[again.Id] = again;
                _recentScriptMenus.Note(again);
                ScriptDialogReceived?.Invoke(this, again);
            }
            catch (ScriptDialogException exception) when (exception.Code == "ScriptDialogMuted")
            {
                _recentScriptMenus.Forget(request.ObjectId);
                AddSystemMessage($"\"{request.ObjectName}\" is blocked, so its menu stays closed.", ChatMessageKind.System);
            }
            catch (Exception exception)
            {
                ReportError(exception);
            }
        }
    }
}

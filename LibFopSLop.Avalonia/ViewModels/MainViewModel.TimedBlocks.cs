using System.Diagnostics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Blocks for an hour, a day or a week (<see cref="TimedBlock"/>).</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_timedBlockInterval = TimeSpan.FromSeconds(15);
        private long _timedBlocksCheckedAt;
        private bool _endsTimedBlocks;

        /// <summary>The end of a person's timed block, or null for a lasting one.</summary>
        public DateTimeOffset? BlockedUntil(Guid agentId) =>
            _settings.TimedBlocks.Find(block => block.AccountId == _selfId && block.AgentId == agentId)?.Until;

        public async Task BlockResidentForAsync(Guid agentId, string name, TimeSpan time)
        {
            if (_session.Client is not { } client || agentId == Guid.Empty || agentId == _selfId)
            {
                return;
            }

            if (client.Chat.IsMuted(agentId) && BlockedUntil(agentId) is null)
            {
                AddSystemMessage($"{RlvContactName(agentId, name)} is blocked already, without an end.", ChatMessageKind.Notice);
                return;
            }

            await BlockResidentAsync(agentId, name, confirm: false).ConfigureAwait(true);
            if (client.Chat.IsMuted(agentId) == false)
            {
                return;
            }

            var block = new TimedBlock(_selfId, agentId, UnhiddenName(agentId, name), DateTimeOffset.Now + time);
            _settings.TimedBlocks.Add(block);
            _settings.Save();
            DiagnosticsHub.Record("timed-block", "Blocked.", block);
            AddSystemMessage($"The block ends {TimedBlock.UntilText(block.Until, DateTimeOffset.Now)}, or when you next sign in after that.", ChatMessageKind.Notice);
        }

        /// <summary>A lasting block, or a removed one, has no end.</summary>
        private void ForgetTimedBlock(Guid agentId)
        {
            if (_settings.TimedBlocks.RemoveAll(block => block.AccountId == _selfId && block.AgentId == agentId) > 0)
            {
                _settings.Save();
            }
        }

        private void TickTimedBlocks()
        {
            if (_settings.TimedBlocks.Count == 0 || _endsTimedBlocks
                || (_timedBlocksCheckedAt != 0 && Stopwatch.GetElapsedTime(_timedBlocksCheckedAt) < s_timedBlockInterval))
            {
                return;
            }

            _timedBlocksCheckedAt = Stopwatch.GetTimestamp();
            _ = EndTimedBlocksAsync(DateTimeOffset.Now);
        }

        internal async Task EndTimedBlocksAsync(DateTimeOffset now)
        {
            if (_session.Client is not { } client || IsConnected == false || _endsTimedBlocks)
            {
                return;
            }

            _endsTimedBlocks = true;
            try
            {
                if (client.Chat.HasLoadedServerMuteList == false)
                {
                    return;
                }

                foreach (var block in _settings.TimedBlocks.Where(block => block.AccountId == _selfId && block.Until <= now).ToArray())
                {
                    // One that was taken away by hand, or in another viewer, needs nothing more
                    if (client.Chat.ServerMutes.FirstOrDefault(mute => mute.Id == block.AgentId) is { } mute)
                    {
                        await client.Chat.RemoveServerMuteAsync(mute.Id, mute.Name, _sessionLifetime.Token).ConfigureAwait(true);
                        AddSystemMessage($"The block of {RlvContactName(block.AgentId, block.Name)} has ended.", ChatMessageKind.Notice);
                        DiagnosticsHub.Record("timed-block", "Ended.", block);
                    }

                    _settings.TimedBlocks.Remove(block);
                    _settings.Save();
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException or ObjectException or MuteListException)
            {
                // Tried again in a while
                DiagnosticsHub.Record("timed-block", "Not ended.", new { error = exception.Message });
            }
            finally
            {
                _endsTimedBlocks = false;
            }
        }
    }
}

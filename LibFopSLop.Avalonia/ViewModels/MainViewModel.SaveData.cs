using System.Diagnostics;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Loads less where data costs something (<see cref="WorldTextureAssetService.SavesData"/>).</summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan s_connectionCheckInterval = TimeSpan.FromSeconds(30);
        private long _connectionCheckedAt;
        private bool? _pretendedMetered;

        public bool IsMetered { get; private set; }

        public bool SavesData { get; private set; }

        internal void PretendMetered(bool? metered) => _pretendedMetered = metered;

        private void TickSaveData()
        {
            if (_connectionCheckedAt == 0 || Stopwatch.GetElapsedTime(_connectionCheckedAt) >= s_connectionCheckInterval)
            {
                _ = CheckConnectionCostAsync();
            }
        }

        internal async Task CheckConnectionCostAsync()
        {
            _connectionCheckedAt = Stopwatch.GetTimestamp();
            if (_settings.SaveData == SaveDataChoice.WhenNeeded)
            {
                IsMetered = _pretendedMetered ?? await Task.Run(ConnectionCost.IsMetered).ConfigureAwait(true);
            }

            var isUsedUp = DataUse.Current is { } data && DataLimit.Step(data.ThisMonth.Total, _settings.MonthlyDataLimitGigabytes) >= DataLimit.UsedUp;
            var saves = _settings.SaveData switch
            {
                SaveDataChoice.Always => true,
                SaveDataChoice.WhenNeeded => IsMetered || isUsedUp,
                _ => false,
            };
            if (SavesData == saves)
            {
                return;
            }

            SavesData = saves;
            _worldTextureAssets.SavesData = saves;
            _renderObjectLodScanRequested = true;
            DiagnosticsHub.Record("save-data", "Saving data changed.", new { saves, choice = _settings.SaveData.ToString(), IsMetered, isUsedUp });
            if (_settings.SaveData == SaveDataChoice.WhenNeeded)
            {
                AddSystemMessage(
                    saves == false ? "Textures load in full again."
                    : IsMetered ? "This connection is metered, so textures load less sharp to save data. Preferences > Network changes that."
                    : "The data you allow for this month is used up, so textures load less sharp. Preferences > Network changes that.",
                    ChatMessageKind.Notice);
            }
        }
    }
}

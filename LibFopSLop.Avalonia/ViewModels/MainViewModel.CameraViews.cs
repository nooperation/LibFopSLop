using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>The camera views to follow the avatar with: the official three, then the resident's own.</summary>
    public sealed partial class MainViewModel
    {
        private const int PresetViewCount = 3;

        public ObservableCollection<string> CameraViewNames { get; } = ["Rear view", "Front view", "Side view"];

        public bool IsOwnCameraView => CameraPresetIndex >= PresetViewCount;

        /// <summary>
        /// The chosen row of <see cref="CameraViewNames"/> (the official camera floater's preset list). Persisted; a change
        /// resets the orbit and zoom.
        /// </summary>
        public int CameraPresetIndex
        {
            get
            {
                var own = _settings.CameraViews.FindIndex(view => view.Name == _settings.CameraView);
                return own >= 0 ? own + PresetViewCount : (int)RenderCamera.Preset;
            }
            set
            {
                if (value < 0 || value >= CameraViewNames.Count || value == CameraPresetIndex)
                {
                    return;
                }

                if (_rlv is { Enabled: true } rlv && rlv.Permissions.GetCameraRestrictions().IsPresetLocked)
                {
                    // RlvActions::isCameraPresetLocked
                    AddSystemMessage("RLV: a script has set the camera view.", ChatMessageKind.Notice);
                    Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(CameraPresetIndex)));
                    return;
                }

                UseCameraView(value);
            }
        }

        /// <summary>The offsets of the present view, or null after telling why it cannot be saved.</summary>
        public (Vector3 Eye, Vector3 Focus)? MeasureCameraView()
        {
            var offsets = RenderCamera.MeasureOwnView();
            if (offsets is null)
            {
                AddSystemMessage("Look at your avatar from nearby first, not through a seat's or script's camera, mouselook or the free camera.", ChatMessageKind.Notice);
            }

            return offsets;
        }

        /// <summary>Keeps a view under a name, in place of one with the same name, and uses it.</summary>
        public void SaveCameraView(string name, Vector3 eye, Vector3 focus)
        {
            var view = new SavedCameraView(name.Trim(), eye, focus);
            if (view.IsUsable() == false)
            {
                return;
            }

            var index = _settings.CameraViews.FindIndex(existing => string.Equals(existing.Name, view.Name, StringComparison.CurrentCultureIgnoreCase));
            if (index >= 0)
            {
                _settings.CameraViews[index] = view;
            }
            else
            {
                index = _settings.CameraViews.Count;
                _settings.CameraViews.Add(view);
            }

            ListCameraViews();
            UseCameraView(index + PresetViewCount);
        }

        /// <summary>Forgets the chosen view, when it is one of the resident's own, and goes back to the preset before it.</summary>
        public void DeleteCameraView()
        {
            var index = CameraPresetIndex - PresetViewCount;
            if (index < 0)
            {
                return;
            }

            _settings.CameraViews.RemoveAt(index);
            _settings.CameraView = string.Empty;
            ListCameraViews();
            UseCameraView((int)RenderCamera.Preset);
        }

        private void UseCameraView(int index)
        {
            if (index >= PresetViewCount)
            {
                var view = _settings.CameraViews[index - PresetViewCount];
                _settings.CameraView = view.Name;
                RenderCamera.SetOwnView((view.EyeOffset(), view.FocusOffset()));
            }
            else
            {
                _settings.CameraView = string.Empty;
                _settings.CameraPreset = index;
                RenderCamera.Preset = (WorldCameraPreset)index;
                RenderCamera.SetOwnView(null);
            }

            _settings.Save();
            OnPropertyChanged(nameof(CameraPresetIndex));
            OnPropertyChanged(nameof(IsOwnCameraView));
            DiagnosticsHub.Record("camera", "Camera view changed.", new { view = CameraViewNames[index] });
        }

        private void ApplySavedCameraView()
        {
            ListCameraViews();
            if (_settings.CameraViews.Find(view => view.Name == _settings.CameraView) is { } chosen)
            {
                RenderCamera.SetOwnView((chosen.EyeOffset(), chosen.FocusOffset()));
            }
        }

        private void ListCameraViews()
        {
            while (CameraViewNames.Count > PresetViewCount)
            {
                CameraViewNames.RemoveAt(CameraViewNames.Count - 1);
            }

            foreach (var view in _settings.CameraViews)
            {
                CameraViewNames.Add(view.Name);
            }
        }
    }
}

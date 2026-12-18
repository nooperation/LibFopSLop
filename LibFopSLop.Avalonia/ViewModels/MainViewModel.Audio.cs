using System.Numerics;
using LibFopSLop.Avalonia.Audio;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// In-world audio (AU1/AU2): the engine is updated from the 100 ms world tick with the camera listener and the
    /// official volume settings; simulator sound triggers play at their region position.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private readonly WorldAudioEngine _audio = new(
            Environment.GetEnvironmentVariable("LIBFOPSLOP_NO_AUDIO") == "1" ? null : WorldAudioEngine.CreateDefaultOutput);

        private readonly System.Diagnostics.Stopwatch _audioClock = System.Diagnostics.Stopwatch.StartNew();
        private bool _audioFetcherSet;

        public WorldAudioEngine Audio => _audio;

        private double AudioNow => _audioClock.Elapsed.TotalSeconds;

        private void EnsureAudioFetcher()
        {
            if (_audioFetcherSet)
            {
                return;
            }

            _audioFetcherSet = true;
            _audio.SetFetcher(async (soundId, token) =>
                _session.Client is { } client ? await client.Inventory.GetSoundAsync(soundId, token).ConfigureAwait(false) : null);
        }

        /// <summary>Region handle + local position to scene coordinates (neighbours shifted like their prims).</summary>
        private bool TryGetAudioScenePosition(ulong regionHandle, Vector3 local, out Vector3 scene)
        {
            scene = local;
            var client = _session.Client;
            AvatarLocation? location;
            try
            {
                location = client?.Avatar.Location;
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            if (location is null)
            {
                return false;
            }

            if (regionHandle == location.RegionHandle)
            {
                return true;
            }

            if (WorldTerrainCoordinates.TryGetSceneOffset(location.RegionHandle, regionHandle, out var offset) == false)
            {
                return false;
            }

            scene = local + offset;
            return true;
        }

        /// <summary>
        /// <c>process_sound_trigger</c> (llviewermessage.cpp:3759-3829). The library has already applied the parcel
        /// hearing, mute and maturity filters; the gesture and collision sound settings are applied here.
        /// </summary>
        private void HandleSoundTrigger(SimSoundTrigger trigger)
        {
            if (trigger.ObjectId == trigger.OwnerId && trigger.OwnerId != SelfId && _settings.EnableGestureSounds == false)
            {
                return;
            }

            if (_settings.EnableCollisionSounds == false && SoundIds.CollisionSounds.Contains(trigger.SoundId))
            {
                return;
            }

            if (TryGetAudioScenePosition(trigger.RegionHandle, trigger.Position, out var scene) == false)
            {
                return;
            }

            EnsureAudioFetcher();
            _audio.Trigger(trigger.SoundId, trigger.OwnerId, trigger.Gain, AudioCategory.Sfx, scene, AudioNow);
        }

        /// <summary>Diagnostics: a positioned SFX one-shot at a scene position.</summary>
        public void PlayWorldSoundForDiagnostics(Guid soundId, Vector3 scenePosition)
        {
            EnsureAudioFetcher();
            _audio.Trigger(soundId, Guid.Empty, 1f, AudioCategory.Sfx, scenePosition, AudioNow);
        }

        /// <summary>A UI sound (forced priority, not positioned): <c>make_ui_sound</c>.</summary>
        public void PlayUiSound(Guid soundId)
        {
            EnsureAudioFetcher();
            _audio.Trigger(soundId, Guid.Empty, 1f, AudioCategory.Ui, null, AudioNow);
        }

        private AudioLevels CurrentAudioLevels()
        {
            var settings = _settings;
            return new AudioLevels(
                (float)settings.AudioLevelMaster,
                settings.MuteSounds ? 0f : (float)settings.AudioLevelSfx,
                settings.MuteUi ? 0f : (float)settings.AudioLevelUi,
                settings.MuteAmbient ? 0f : (float)settings.AudioLevelAmbient,
                Math.Clamp((float)settings.AudioLevelRolloff, 0f, 10f),
                Math.Clamp((float)settings.AudioLevelUnderwaterRolloff, 0f, 10f),
                Math.Clamp((float)settings.AudioLevelDoppler, 0f, 10f),
                // audio_update_volume: setMuted(mute_audio || progress_view_visible); the world-settling cover is this
                // viewer's teleport/login progress screen.
                settings.MuteAudio || (settings.MuteWhenMinimized && IsWindowActive == false) || IsWorldSettling);
        }

        /// <summary><c>audio_update_listener</c> + <c>audio_update_volume</c> + <c>LLAudioEngine::idle</c>, per world tick.</summary>
        private void UpdateAudio()
        {
            var pose = RenderCamera.CapturePose();
            var at = pose.Focus - pose.Eye;
            at = at.LengthSquared() > 1e-8f ? Vector3.Normalize(at) : Vector3.UnitX;
            var right = Vector3.Cross(at, Vector3.UnitZ);
            right = right.LengthSquared() > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitY;
            var up = Vector3.Cross(right, at);
            var position = pose.Eye;
            Vector3 velocity = Vector3.Zero;
            try
            {
                if (_session.Client is { } client)
                {
                    velocity = ListenerVelocity(client);
                    if (_settings.MediaSoundsEarLocation == 1 && client.Avatar.Location is { } location)
                    {
                        position = location.Position;
                    }
                }
            }
            catch (InvalidOperationException)
            {
            }

            var underWater = RenderWaterHeight is { } water && pose.Eye.Z < water;
            PreloadUiSounds();
            UpdateObjectSounds();
            PlayPendingFootsteps(_session.Client);
            var levels = CurrentAudioLevels();
            UpdateParcelMusicGain(new AudioMuteState(_settings.MuteAudio || (_settings.MuteWhenMinimized && IsWindowActive == false)));
            UpdateWindNoise(levels);
            _audio.Update(new AudioListener(position, at, up, velocity, underWater), levels, AudioNow);
        }
    }
}

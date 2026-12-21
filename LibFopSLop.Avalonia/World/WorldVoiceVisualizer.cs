using System.Numerics;
using LibFopSLop.Jpeg2000;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>One avatar's voice state for the voice dot: in the channel, speaking, and its power (0..1).</summary>
    public readonly record struct WorldVoiceIndicator(bool Speaking, float Amplitude);

    /// <summary>
    /// The avatars in the spatial voice channel, written by the view model's 50 ms voice poll and read by the viewport's
    /// tag pass. Lock-protected; the reader copies into its own reusable dictionary, so neither side allocates per frame.
    /// </summary>
    public sealed class WorldVoiceIndicators
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<Guid, WorldVoiceIndicator> _entries = [];
        private readonly List<Guid> _stale = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>Replaces the set with <paramref name="update"/>: entries not in it are removed.</summary>
        public void Replace(IReadOnlyDictionary<Guid, WorldVoiceIndicator> update)
        {
            lock (_gate)
            {
                _stale.Clear();
                foreach (var id in _entries.Keys)
                {
                    if (update.ContainsKey(id) == false)
                    {
                        _stale.Add(id);
                    }
                }

                foreach (var id in _stale)
                {
                    _entries.Remove(id);
                }

                foreach (var (id, indicator) in update)
                {
                    _entries[id] = indicator;
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
            }
        }

        public bool TryGet(Guid avatarId, out WorldVoiceIndicator indicator)
        {
            lock (_gate)
            {
                return _entries.TryGetValue(avatarId, out indicator);
            }
        }

        public void CopyTo(Dictionary<Guid, WorldVoiceIndicator> target)
        {
            target.Clear();
            lock (_gate)
            {
                foreach (var (id, indicator) in _entries)
                {
                    target[id] = indicator;
                }
            }
        }
    }

    /// <summary>
    /// LLVoiceVisualizer lip sync and gesticulation (llvoicevisualizer.cpp:219-324, :538-553) with the settings.xml
    /// defaults: LipSyncOohAahRate 24, LipSyncOoh/LipSyncAah digit strings (digit x 0.11 per frame) and the power transfer
    /// strings that scale them by the speaking amplitude.
    /// </summary>
    public static class WorldLipSync
    {
        /// <summary>Lipsync_Ooh (avatar_lad.xml id 71) and Lipsync_Aah (id 70); the official falls back to Express_Kiss/Express_Open_Mouth.</summary>
        public const int OohParameter = 71;
        public const int AahParameter = 70;
        public const float OohAahRate = 24f;

        private static readonly float[] s_ooh = Digits("1247898743223344444443200000");
        private static readonly float[] s_aah = Digits("257998776531013446642343");
        private static readonly float[] s_oohTransfer = Digits("0012345566778899");
        private static readonly float[] s_aahTransfer = Digits("0000123456789");

        /// <summary>lipSyncOohAah: morph amounts 0..1 at <paramref name="secondsSpeaking"/> since speech began.</summary>
        public static (float Ooh, float Aah) Weights(double secondsSpeaking, float amplitude)
        {
            var oohIndex = Math.Min((int)(s_oohTransfer.Length * Math.Max(0f, amplitude)), s_oohTransfer.Length - 1);
            var aahIndex = Math.Min((int)(s_aahTransfer.Length * Math.Max(0f, amplitude)), s_aahTransfer.Length - 1);
            var frames = (long)(Math.Max(0, secondsSpeaking) * OohAahRate);
            return (
                s_oohTransfer[oohIndex] * s_ooh[frames % s_ooh.Length],
                s_aahTransfer[aahIndex] * s_aah[frames % s_aah.Length]);
        }

        /// <summary>
        /// getCurrentGesticulationLevel with the default 0.2..1.0 range: -1 off, 0 low (/voicelevel1), 1 medium, 2 high.
        /// </summary>
        public static int GesticulationLevel(float amplitude)
        {
            const float min = 0.2f;
            const float range = 1.0f - min;
            return amplitude > min + (range * 0.5f) ? 2 : amplitude > min + (range * 0.25f) ? 1 : amplitude > min ? 0 : -1;
        }

        /// <summary>lipStringToF32s: each character's low four bits (ceiling 9) times 0.11.</summary>
        private static float[] Digits(string text)
        {
            var values = new float[Math.Max(1, text.Length)];
            for (var i = 0; i < text.Length; i++)
            {
                values[i] = 0.11f * Math.Min(9, text[i] % 16);
            }

            return values;
        }
    }

    /// <summary>
    /// LLVoiceVisualizer (newview/llvoicevisualizer.cpp:51-62, render :330-516): a 0.1 m camera-facing dot 0.3 m above the
    /// name tag anchor at 0.7 opacity, and up to six expanding wave billboards while the avatar speaks. Waves fade over
    /// 0.4 s, grow by amplitude x1.5 per second up to 1.5x and then pop back; their colour runs grey (below 0.2) to green,
    /// and red at or above OVERDRIVEN_POWER_LEVEL 0.7.
    /// </summary>
    public sealed class WorldVoiceVisualizerState
    {
        public const int WaveCount = 7; // NUM_VOICE_SYMBOL_WAVES (index 0 is the dot, never active as a wave)
        public const float HeightAboveHead = 0.3f;
        public const float RedThreshold = 0.7f;
        public const float GreenThreshold = 0.2f;
        public const float FadeOutDuration = 0.4f;
        public const float ExpansionRate = 1.0f;
        public const float ExpansionMax = 1.5f;
        public const float WaveWidthScale = 0.03f;
        public const float WaveHeightScale = 0.02f;
        public const float BaseBrightness = 0.7f;
        public const float DotSize = 0.05f;
        public const float DotOpacity = 0.7f;
        public const float WaveMotionRate = 1.5f;

        private readonly bool[] _waveActive = new bool[WaveCount];
        private readonly float[] _waveOpacity = new float[WaveCount];
        private readonly double[] _waveFadeStart = new double[WaveCount];
        private readonly float[] _waveExpansion = new float[WaveCount];
        private double _currentTime = double.NaN;
        private double _previousTime;

        public WorldVoiceVisualizerState()
        {
            for (var i = 0; i < WaveCount; i++)
            {
                _waveOpacity[i] = 1f;
                _waveExpansion[i] = 1f;
            }
        }

        /// <summary>The last frame this state was stepped, for pruning avatars that left voice.</summary>
        public long LastFrame { get; set; }

        public bool CurrentlySpeaking { get; private set; }

        public float Amplitude { get; private set; }

        /// <summary>The colour waves are tinted with this frame, as a 0..9 bucket (0 grey .. 8 green, 9 red).</summary>
        public int ColorBucket { get; private set; }

        /// <summary>
        /// Advances one rendered frame at <paramref name="seconds"/>: idleUpdateVoiceVisualizer's start/stop speaking and
        /// amplitude, then render()'s wave trigger, fade and expansion.
        /// </summary>
        public void Step(double seconds, bool speaking, float amplitude)
        {
            if (double.IsNaN(_currentTime))
            {
                _currentTime = seconds;
                for (var i = 0; i < WaveCount; i++)
                {
                    _waveFadeStart[i] = seconds;
                }
            }

            if (speaking)
            {
                CurrentlySpeaking = true;
                Amplitude = amplitude;
            }
            else if (CurrentlySpeaking)
            {
                CurrentlySpeaking = false;
                Amplitude = 0f;
            }

            _previousTime = _currentTime;
            _currentTime = seconds;
            if (CurrentlySpeaking)
            {
                var fraction = MathF.Min(1f, (Amplitude - 0.2f) / (0.7f - 0.2f));
                var level = 1 + (int)(fraction * (WaveCount - 2));
                for (var i = 0; i < level + 1 && i < WaveCount; i++)
                {
                    _waveActive[i] = true;
                    _waveOpacity[i] = 1f;
                    _waveFadeStart[i] = _currentTime;
                }
            }

            ColorBucket = Amplitude >= RedThreshold
                ? 9
                : Amplitude < GreenThreshold
                    ? 0
                    : 1 + (int)MathF.Round(Math.Clamp((Amplitude - GreenThreshold) / (1f - GreenThreshold), 0f, 1f) * 7f);
            var timeSlice = (float)(_currentTime - _previousTime);
            var waveSpeed = Amplitude * WaveMotionRate;
            for (var i = 0; i < WaveCount; i++)
            {
                if (_waveActive[i] == false)
                {
                    continue;
                }

                _waveOpacity[i] = 1f - ((float)(_currentTime - _waveFadeStart[i]) / FadeOutDuration);
                if (_waveOpacity[i] < 0f)
                {
                    _waveFadeStart[i] = _currentTime;
                    _waveOpacity[i] = 0f;
                    _waveActive[i] = false;
                }

                _waveExpansion[i] *= 1f + (ExpansionRate * timeSlice * waveSpeed);
                if (_waveExpansion[i] > ExpansionMax)
                {
                    _waveExpansion[i] = 1f;
                }
            }
        }

        /// <summary>True while any wave is still visible (the tag pass keeps redrawing).</summary>
        public bool Animating
        {
            get
            {
                for (var i = 1; i < WaveCount; i++)
                {
                    if (_waveActive[i] && _waveOpacity[i] > 0f)
                    {
                        return true;
                    }
                }

                return CurrentlySpeaking;
            }
        }

        /// <summary>Wave <paramref name="index"/> (1-6): its half extents in metres and opacity, or false when it is not drawn.</summary>
        public bool TryGetWave(int index, out Vector2 halfExtents, out float opacity)
        {
            if (index <= 0 || index >= WaveCount || _waveActive[index] == false || _waveOpacity[index] <= 0f)
            {
                halfExtents = default;
                opacity = 0f;
                return false;
            }

            halfExtents = new Vector2(index * WaveWidthScale * _waveExpansion[index], index * WaveHeightScale * _waveExpansion[index]);
            opacity = _waveOpacity[index];
            return true;
        }

        /// <summary>The wave tint for a colour bucket (render()'s grey-to-green ramp and the red overdrive colour).</summary>
        public static Vector3 BucketColor(int bucket)
        {
            if (bucket >= 9)
            {
                return new Vector3(1f, 0.2f, 0.2f);
            }

            if (bucket <= 0)
            {
                return new Vector3(BaseBrightness);
            }

            var fraction = bucket / 8f;
            return new Vector3(
                BaseBrightness - (fraction * BaseBrightness),
                BaseBrightness + (fraction * (1f - BaseBrightness)),
                BaseBrightness - (fraction * BaseBrightness));
        }

        private static readonly Lazy<WorldTextureAsset?> s_dot = new(() => Decode("voice_meter_dot.j2c"));
        private static readonly Lazy<WorldTextureAsset?> s_rings = new(() => Decode("voice_meter_rings.j2c"));

        /// <summary>The official <c>skins/default/textures/voice_meter_dot.j2c</c>.</summary>
        public static WorldTextureAsset? DotAsset => s_dot.Value;

        /// <summary>The official <c>skins/default/textures/voice_meter_rings.j2c</c> (every wave uses it).</summary>
        public static WorldTextureAsset? RingsAsset => s_rings.Value;

        private static WorldTextureAsset? Decode(string name)
        {
            try
            {
                using var stream = typeof(WorldVoiceVisualizerState).Assembly.GetManifestResourceStream("LibFopSLop.Avalonia.World.Assets." + name);
                if (stream is null)
                {
                    return null;
                }

                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                var bitmap = Jpeg2000Decoder.DecodeRgba(memory.ToArray());
                return bitmap.Width > 0 && bitmap.Height > 0 && bitmap.Rgba.Length == bitmap.Width * bitmap.Height * 4
                    ? new WorldTextureAsset(Guid.Empty, bitmap.Width, bitmap.Height, bitmap.Rgba, HasAlpha: true)
                    : null;
            }
            catch (Exception exception) when (exception is FormatException or InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException)
            {
                return null;
            }
        }
    }
}

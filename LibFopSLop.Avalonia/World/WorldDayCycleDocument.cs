using System.Globalization;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// An editable day cycle (EV3, <c>LLSettingsDay</c> as <c>LLFloaterEditExtDayCycle</c> edits it): track 0 is water,
    /// tracks 1-4 are the ground and three altitude skies, each a position-sorted list of keyframes (0..1 of the day)
    /// holding a sky or water frame. The rules are the editor's: positions snap to the 0.005 slider increment, keyframes
    /// keep 0.026 apart (overlap_threshold), at most 20 per track (max_sliders), the water and ground tracks keep at
    /// least one keyframe, and selection finds a keyframe within DEFAULT_FRAME_SLOP_FACTOR (0.02501).
    /// </summary>
    public sealed class WorldDayCycleDocument
    {
        public const int TrackCount = 5;
        public const int WaterTrack = 0;
        public const int GroundTrack = 1;
        public const float Increment = 0.005f;
        public const float OverlapThreshold = 0.026f;
        public const float FrameSlop = 0.02501f;
        public const int MaxKeyframes = 20;

        private readonly List<Keyframe>[] _tracks;

        private WorldDayCycleDocument(string name, List<Keyframe>[] tracks)
        {
            Name = name;
            _tracks = tracks;
        }

        /// <summary>One keyframe: a position and the frame it holds (shared, immutable LLSD maps).</summary>
        public readonly record struct Keyframe(float Position, LlsdXml.Map Frame);

        public string Name { get; set; }

        public IReadOnlyList<Keyframe> Track(int track) => _tracks[track];

        public static bool IsWater(int track) => track == WaterTrack;

        /// <summary>The track kind as the settings editor sees it.</summary>
        public static SettingsEditorKind KindOf(int track) => IsWater(track) ? SettingsEditorKind.Water : SettingsEditorKind.Sky;

        /// <summary>
        /// Reads a day cycle from parsed environment settings (an inventory day or a region/parcel environment): each
        /// track's keyframes with their frames. Null without a water or ground keyframe.
        /// </summary>
        public static WorldDayCycleDocument? FromEnvironment(EnvironmentSettings settings, string name)
        {
            var tracks = NewTracks();
            for (var index = 0; index < Math.Min(TrackCount, settings.Tracks.Count); index++)
            {
                foreach (var keyframe in settings.Tracks[index].Keyframes)
                {
                    if (settings.Frames.GetValueOrDefault(keyframe.KeyName) is LlsdXml.Map frame && double.IsFinite(keyframe.Position))
                    {
                        var position = Snap((float)keyframe.Position);
                        if (tracks[index].Exists(existing => existing.Position == position) == false)
                        {
                            tracks[index].Add(new Keyframe(position, frame));
                        }
                    }
                }

                tracks[index].Sort(static (left, right) => left.Position.CompareTo(right.Position));
            }

            return tracks[WaterTrack].Count == 0 || tracks[GroundTrack].Count == 0 ? null : new WorldDayCycleDocument(name, tracks);
        }

        /// <summary>A one-keyframe day from a sky and a water frame (the default day's shape).</summary>
        public static WorldDayCycleDocument FromFrames(LlsdXml.Map sky, LlsdXml.Map water, string name)
        {
            var tracks = NewTracks();
            tracks[WaterTrack].Add(new Keyframe(0, water));
            tracks[GroundTrack].Add(new Keyframe(0, sky));
            return new WorldDayCycleDocument(name, tracks);
        }

        /// <summary>
        /// The settings document (LLSettingsDay::getSettings, llsettingsdaycycle.cpp:146-196): <c>tracks</c> of
        /// {key_keyframe, key_name}, and <c>frames</c> by key name with each frame's name/id/hash dropped. Identical frames
        /// share one key, as the content hash does upstream.
        /// </summary>
        public LlsdXml.Map ToDocument()
        {
            var frames = new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal);
            var keys = new Dictionary<LlsdXml.Map, string>(ReferenceEqualityComparer.Instance);
            var tracks = new List<LlsdXml.Value>(TrackCount);
            foreach (var track in _tracks)
            {
                var entries = new List<LlsdXml.Value>(track.Count);
                foreach (var keyframe in track)
                {
                    if (keys.TryGetValue(keyframe.Frame, out var key) == false)
                    {
                        key = "frame_" + keys.Count.ToString(CultureInfo.InvariantCulture);
                        keys[keyframe.Frame] = key;
                        frames[key] = WithoutIdentity(keyframe.Frame);
                    }

                    entries.Add(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
                    {
                        ["key_keyframe"] = new LlsdXml.Scalar<double>(keyframe.Position),
                        ["key_name"] = new LlsdXml.Scalar<string>(key),
                    }));
                }

                tracks.Add(new LlsdXml.Array(entries));
            }

            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["type"] = new LlsdXml.Scalar<string>("daycycle"),
                ["name"] = new LlsdXml.Scalar<string>(Name),
                ["tracks"] = new LlsdXml.Array(tracks),
                ["frames"] = new LlsdXml.Map(frames),
            });
        }

        /// <summary>The keyframe within <see cref="FrameSlop"/> of <paramref name="position"/> (wrapping), nearest first.</summary>
        public Keyframe? Near(int track, float position)
        {
            Keyframe? best = null;
            var bestDistance = float.MaxValue;
            foreach (var keyframe in _tracks[track])
            {
                var distance = WrappingDistance(keyframe.Position, position);
                if (distance <= FrameSlop && distance < bestDistance)
                {
                    best = keyframe;
                    bestDistance = distance;
                }
            }

            return best;
        }

        /// <summary>isAddingFrameAllowed: no keyframe within the slop, room on the track, and spacing kept.</summary>
        public bool CanAdd(int track, float position) =>
            _tracks[track].Count < MaxKeyframes && Near(track, position) is null && Clear(track, Snap(position), ignore: null);

        /// <summary>isRemovingFrameAllowed: the water and ground tracks keep one keyframe.</summary>
        public bool CanRemove(int track) => _tracks[track].Count > (track <= GroundTrack ? 1 : 0);

        public bool Add(int track, float position, LlsdXml.Map frame)
        {
            if (CanAdd(track, position) == false)
            {
                return false;
            }

            Insert(track, new Keyframe(Snap(position), frame));
            return true;
        }

        public bool Remove(int track, float position)
        {
            if (CanRemove(track) == false)
            {
                return false;
            }

            return _tracks[track].RemoveAll(keyframe => keyframe.Position == position) > 0;
        }

        /// <summary>
        /// moveTrackKeyframe through the frame slider: moves (or with <paramref name="copy"/>, Shift-drag copies) the keyframe
        /// at <paramref name="from"/>, refusing a target closer than the overlap threshold to another keyframe.
        /// </summary>
        public bool Move(int track, float from, float to, bool copy = false)
        {
            to = Snap(to);
            var index = _tracks[track].FindIndex(keyframe => keyframe.Position == from);
            if (index < 0 || MathF.Abs(from - to) < 0.0001f || Clear(track, to, ignore: copy ? null : from) == false
                || (copy && _tracks[track].Count >= MaxKeyframes))
            {
                return false;
            }

            var frame = _tracks[track][index].Frame;
            if (copy == false)
            {
                _tracks[track].RemoveAt(index);
            }

            Insert(track, new Keyframe(to, frame));
            return true;
        }

        /// <summary>Replaces the frame of the keyframe at <paramref name="position"/> (a panel edit).</summary>
        public bool Replace(int track, float position, LlsdXml.Map frame)
        {
            var index = _tracks[track].FindIndex(keyframe => keyframe.Position == position);
            if (index < 0)
            {
                return false;
            }

            _tracks[track][index] = new Keyframe(position, frame);
            return true;
        }

        /// <summary>onClearTrack: altitude skies empty out; water and ground keep their first keyframe.</summary>
        public void ClearTrack(int track)
        {
            if (track <= GroundTrack)
            {
                if (_tracks[track].Count > 1)
                {
                    _tracks[track].RemoveRange(1, _tracks[track].Count - 1);
                }
            }
            else
            {
                _tracks[track].Clear();
            }
        }

        /// <summary>cloneTrack: copies another sky track's keyframes over this one; water and sky never mix.</summary>
        public bool CloneTrack(int source, int destination)
        {
            if (source == destination || IsWater(source) != IsWater(destination) || _tracks[source].Count == 0)
            {
                return false;
            }

            _tracks[destination].Clear();
            _tracks[destination].AddRange(_tracks[source]);
            return true;
        }

        /// <summary>
        /// The frame showing at <paramref name="position"/> on <paramref name="track"/> (LLTrackBlenderLoopingManual): the
        /// looping blend of the bounding keyframes. An empty altitude sky falls back to the next lower populated sky.
        /// </summary>
        public LlsdXml.Map? Blend(int track, float position)
        {
            while (track > GroundTrack && _tracks[track].Count == 0)
            {
                track--;
            }

            var keyframes = _tracks[track];
            if (keyframes.Count == 0)
            {
                return null;
            }

            var bounding = new EnvironmentKeyframe[keyframes.Count];
            for (var index = 0; index < keyframes.Count; index++)
            {
                bounding[index] = new EnvironmentKeyframe(keyframes[index].Position, index.ToString(CultureInfo.InvariantCulture), string.Empty, null);
            }

            var (first, second, blend) = WorldEnvironment.BoundingKeyframes(bounding, position);
            var a = keyframes[int.Parse(first.KeyName, CultureInfo.InvariantCulture)].Frame;
            var b = keyframes[int.Parse(second.KeyName, CultureInfo.InvariantCulture)].Frame;
            return ReferenceEquals(a, b) || blend <= 0f ? a : blend >= 1f ? b : WorldPersonalSky.Blend(a, b, blend);
        }

        public static float Snap(float position)
        {
            var snapped = MathF.Round(position / Increment) * Increment;
            snapped = MathF.Round(snapped, 3);
            return snapped >= 1f ? 0f : Math.Max(0f, snapped);
        }

        public static float WrappingDistance(float a, float b)
        {
            var distance = MathF.Abs(a - b);
            return MathF.Min(distance, 1f - distance);
        }

        private bool Clear(int track, float position, float? ignore)
        {
            foreach (var keyframe in _tracks[track])
            {
                if (ignore is { } skip && keyframe.Position == skip)
                {
                    continue;
                }

                if (WrappingDistance(keyframe.Position, position) < OverlapThreshold)
                {
                    return false;
                }
            }

            return true;
        }

        private void Insert(int track, Keyframe keyframe)
        {
            var list = _tracks[track];
            var index = list.FindIndex(existing => existing.Position > keyframe.Position);
            list.Insert(index < 0 ? list.Count : index, keyframe);
        }

        private static List<Keyframe>[] NewTracks()
        {
            var tracks = new List<Keyframe>[TrackCount];
            for (var index = 0; index < TrackCount; index++)
            {
                tracks[index] = [];
            }

            return tracks;
        }

        /// <summary>llsd_clone without name/id/hash (getSettings drops them from each frame).</summary>
        private static LlsdXml.Map WithoutIdentity(LlsdXml.Map frame)
        {
            if (frame.Entries.ContainsKey("name") == false && frame.Entries.ContainsKey("id") == false && frame.Entries.ContainsKey("hash") == false)
            {
                return frame;
            }

            var entries = new Dictionary<string, LlsdXml.Value>(frame.Entries, StringComparer.Ordinal);
            entries.Remove("name");
            entries.Remove("id");
            entries.Remove("hash");
            return new LlsdXml.Map(entries);
        }
    }
}

using System.Numerics;
using LibFopSLop.Avalonia.Audio;

namespace LibFopSLop.Avalonia.Tests
{
    public sealed class WorldAudioEngineTests
    {
        private static readonly AudioListener s_listener = new(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.Zero, false);

        [Fact]
        public void AMissingOutputDeviceFallsBackToTheDefaultOne()
        {
            string?[] devices = ["{0.0.0.00000000}.{speakers}", null, "{0.0.0.00000000}.{headset}"];
            Assert.Equal(2, SoundOutput.Find("{0.0.0.00000000}.{HEADSET}", devices.Length, number => devices[number]));
            Assert.Equal(-1, SoundOutput.Find("{0.0.0.00000000}.{gone}", devices.Length, number => devices[number]));
        }

        [Fact]
        public void SpatialMathMatchesOpenAlDefaults()
        {
            Assert.Equal(1f, AudioSpatial.DistanceGain(0.5f, 1f));
            Assert.Equal(1f / 10f, AudioSpatial.DistanceGain(10f, 1f), 5);
            Assert.Equal(1f / 46f, AudioSpatial.DistanceGain(10f, 5f), 5);
            // Listener at the origin facing +X with +Z up: +Y is to the left.
            var (left, right) = AudioSpatial.Pan(new Vector3(0, 5, 0), Vector3.UnitX, Vector3.UnitZ);
            Assert.Equal((1f, 0f), (left, right));
            (left, right) = AudioSpatial.Pan(new Vector3(5, 0, 0), Vector3.UnitX, Vector3.UnitZ);
            Assert.Equal(left, right, 5);
            // A source approaching at 34.33 m/s raises the pitch by 1/(1-0.1).
            Assert.Equal(1f / 0.9f, AudioSpatial.DopplerPitch(new Vector3(10, 0, 0), Vector3.Zero, new Vector3(-34.33f, 0, 0), 1f), 4);
            Assert.Equal(0.25f, AudioSpatial.Priority(1f, 4f, forced: false, muted: false));
        }

        [Fact]
        public void ClipMixesIntoTheOutputWithDistanceAndPan()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 44100).ToArray(), 1, 44100);
            var source = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, new Vector3(0, 4, 0), loop: false, now: 0);
            Deliver(engine, source, clip);
            engine.Update(s_listener, AudioLevels.Defaults with { Sfx = 1f }, now: 0);

            var buffer = new float[2048];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            // Source 4 m to the left: gain 1/4, all on the left channel, sample value 0.5.
            Assert.Equal(0.125f, buffer[0], 3);
            Assert.Equal(0f, buffer[1], 3);
            Assert.True(engine.Mixer.TakePeak() > 0.12f);
        }

        [Fact]
        public void ASoundTheUserTurnedDownIsQuieterWhereverItPlays()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 44100).ToArray(), 1, 44100);
            var other = new AudioClip(Guid.NewGuid(), new short[441], 1, 44100);
            var quiet = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, new Vector3(0, 4, 0), loop: false, now: 0);
            var plain = engine.AddSource(Guid.NewGuid(), other.Id, Guid.Empty, 1f, AudioCategory.Sfx, new Vector3(0, 4, 0), loop: false, now: 0);
            Deliver(engine, quiet, clip);
            Deliver(engine, plain, other);
            engine.SoundLevels = new Dictionary<Guid, float> { [clip.Id] = 0.5f };
            engine.Update(s_listener, AudioLevels.Defaults with { Sfx = 1f }, now: 0);

            var buffer = new float[2048];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            Assert.Equal(0.0625f, buffer[0], 3);
            Assert.Equal((0.5f, 1f), (quiet.Level, plain.Level));
            Assert.True(quiet.Priority < plain.Priority);
        }

        [Fact]
        public void OnlyTheThirtyHighestPrioritySourcesTakeChannels()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var clip = new AudioClip(Guid.NewGuid(), new short[441], 1, 44100);
            var sources = new List<AudioSource>();
            for (var index = 0; index < 40; index++)
            {
                var source = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, new Vector3(index + 1, 0, 0), loop: true, now: 0);
                Deliver(engine, source, clip);
                sources.Add(source);
            }

            engine.Update(s_listener, AudioLevels.Defaults, now: 0);
            Assert.Equal(WorldAudioEngine.MaxChannels, sources.Count(source => source.HasChannel));
            Assert.True(sources.Take(30).All(source => source.HasChannel));
            Assert.True(sources.Skip(30).All(source => source.HasChannel == false));
        }

        [Fact]
        public void FinishedOneShotsAreRemovedAndLoopsWrap()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var clip = new AudioClip(Guid.NewGuid(), new short[100], 1, 44100);
            var once = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: false, now: 0);
            var loop = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: true, now: 0);
            Deliver(engine, once, clip);
            Deliver(engine, loop, clip);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0);
            // 1024 output frames at 48 kHz cover ~940 source frames: the one-shot ends, the loop wraps 9 times.
            engine.Mixer.Read(new float[2048], 0, 2048);
            Assert.True(once.Done);
            Assert.True(loop.Voice.Wraps >= 5);
            engine.Update(s_listener, AudioLevels.Defaults, now: 1);
            Assert.Null(engine.GetSource(once.Key));
            Assert.NotNull(engine.GetSource(loop.Key));
        }

        [Fact]
        public void ClipPlaybackResamplesToTheDeviceRateAndFinishesOnce()
        {
            // 24 kHz mono at half scale: every device frame advances half a source frame, so 100 source frames last
            // 200 device frames, then silence and one Finished.
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 100).ToArray(), 1, 24000);
            var source = new ClipPlaybackSource(clip) { Volume = 0.5f };
            var finished = 0;
            source.Finished += () => finished++;
            var buffer = new float[2 * 150];
            source.Read(buffer);
            Assert.All(buffer, sample => Assert.Equal(0.25f, sample, 4));
            Assert.False(source.IsFinished);
            source.Read(buffer);
            Assert.Equal(0.25f, buffer[2 * 49], 4);
            Assert.Equal(0f, buffer[2 * 51]);
            Assert.True(source.IsFinished);
            source.Read(buffer);
            Assert.All(buffer, sample => Assert.Equal(0f, sample));
            Assert.Equal(1, finished);
        }

        [Fact]
        public void OutputIsSilentAfterAOneShotFinishes()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 300).ToArray(), 1, 44100);
            var source = engine.Trigger(clip.Id, Guid.Empty, 1f, AudioCategory.Ui, null, now: 0)!;
            Deliver(engine, source, clip);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0);
            var buffer = new float[2048];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            Assert.True(engine.Mixer.TakePeak() > 0f);
            engine.Update(s_listener, AudioLevels.Defaults, now: 1);
            Assert.Equal(0, engine.SourceCount);
            engine.Mixer.Read(buffer, 0, buffer.Length);
            engine.Mixer.Read(buffer, 0, buffer.Length);
            Assert.Equal(0f, engine.Mixer.TakePeak());
        }

        [Fact]
        public void PendingTriggersExpireAndMutedEngineDropsTriggers()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var pending = engine.Trigger(Guid.NewGuid(), Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, now: 0);
            Assert.NotNull(pending);
            engine.Update(s_listener, AudioLevels.Defaults, now: WorldAudioEngine.PendingTriggerTimeoutSeconds + 1);
            Assert.Equal(0, engine.SourceCount);
            engine.Update(s_listener, AudioLevels.Defaults with { Muted = true }, now: 20);
            Assert.Null(engine.Trigger(Guid.NewGuid(), Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, now: 20));
        }

        [Fact]
        public void SyncSlaveWaitsForTheMasterToLoop()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var masterClip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)1000, 4410).ToArray(), 1, 44100);
            var slaveClip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)1000, 8820).ToArray(), 1, 44100);
            var master = engine.AddSource(Guid.NewGuid(), masterClip.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: true, now: 0, syncMaster: true);
            var slave = engine.AddSource(Guid.NewGuid(), slaveClip.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: true, now: 0, syncSlave: true);
            Deliver(engine, master, masterClip);
            Deliver(engine, slave, slaveClip);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0);
            var buffer = new float[2000];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            Assert.True(slave.Voice.Waiting);
            Assert.Equal(0, slave.Voice.Cursor);

            // Mix past the master's 0.1 s loop point; the next update starts the slave at the master's offset.
            for (var read = 0; read < 4; read++)
            {
                engine.Mixer.Read(buffer, 0, buffer.Length);
            }

            Assert.True(master.Voice.Wraps >= 1);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0.2);
            Assert.False(slave.Voice.Waiting);
            Assert.Equal(master.Voice.Cursor, slave.Voice.Cursor, 3);
        }

        [Fact]
        public void IdleLongSoundsAreLetGoOfAndPlayingOrShortOnesStay()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var longSamples = (int)WorldAudioEngine.ShortClipBytes;
            var playing = new AudioClip(Guid.NewGuid(), new short[longSamples], 1, 44100);
            var idle = new AudioClip(Guid.NewGuid(), new short[longSamples], 1, 44100);
            var step = new AudioClip(Guid.NewGuid(), new short[441], 1, 44100);
            engine.CacheClipForTests(playing);
            engine.CacheClipForTests(idle);
            engine.CacheClipForTests(step);
            var source = engine.AddSource(Guid.NewGuid(), playing.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: true, now: 0);
            engine.DeliverClip(playing);

            Assert.Equal(0, engine.ReleaseIdleClips(WorldAudioEngine.ClipIdleTime, WorldAudioEngine.ShortClipBytes));
            Assert.Equal(idle.Bytes, engine.ReleaseIdleClips(TimeSpan.Zero, WorldAudioEngine.ShortClipBytes));
            Assert.Equal((2, playing.Bytes + step.Bytes, 0), engine.ClipStats());
            Assert.Equal(step.Bytes, engine.ReleaseIdleClips(TimeSpan.Zero, 0));
            Assert.Same(playing, source!.Voice.Clip);

            engine.CacheClipForTests(idle);
            Assert.Equal(playing.Bytes + idle.Bytes, engine.ClipStats().Bytes);
        }

        [Fact]
        public void QueuedSoundStartsWhenTheCurrentOneEnds()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            var first = new AudioClip(Guid.NewGuid(), new short[200], 1, 44100);
            var second = new AudioClip(Guid.NewGuid(), new short[44100], 1, 44100);
            var source = engine.AddSource(Guid.NewGuid(), first.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: false, now: 0);
            Deliver(engine, source, first);
            engine.CacheClipForTests(second);
            engine.Queue(source, second.Id);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0);
            engine.Mixer.Read(new float[1024], 0, 1024);
            Assert.True(source.Done);
            engine.Update(s_listener, AudioLevels.Defaults, now: 0.1);
            Assert.Equal(second.Id, source.SoundId);
            Assert.False(source.Done);
            Assert.NotNull(engine.GetSource(source.Key));
        }

        [Fact]
        public void ADeliveredOneShotIsAudibleBeforeTheNextUpdate()
        {
            // Updates run every 50 ms; a short sound must not spend that time as a silent virtual voice.
            using var engine = new WorldAudioEngine(outputFactory: null);
            engine.Update(s_listener, AudioLevels.Defaults with { Sfx = 1f }, now: 0);
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 4410).ToArray(), 1, 44100);
            var source = engine.Trigger(clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, new Vector3(0, 4, 0), now: 0)!;
            engine.DeliverClip(clip);
            Assert.True(source.HasChannel);

            var buffer = new float[2048];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            // First sample at full target gain: 4 m to the left, 0.5 × 1/4.
            Assert.Equal(0.125f, buffer[0], 3);
            Assert.Equal(0f, buffer[1], 3);
        }

        [Fact]
        public void AMutedSourceIsNotAdmittedEarly()
        {
            using var engine = new WorldAudioEngine(outputFactory: null);
            engine.Update(s_listener, AudioLevels.Defaults with { Sfx = 1f }, now: 0);
            var clip = new AudioClip(Guid.NewGuid(), Enumerable.Repeat((short)16384, 4410).ToArray(), 1, 44100);
            var source = engine.AddSource(Guid.NewGuid(), clip.Id, Guid.Empty, 1f, AudioCategory.Sfx, Vector3.UnitX, loop: true, now: 0);
            source.Muted = true;
            engine.DeliverClip(clip);
            Assert.False(source.HasChannel);
            var buffer = new float[2048];
            engine.Mixer.Read(buffer, 0, buffer.Length);
            Assert.Equal(0f, engine.Mixer.TakePeak());
        }

        private static void Deliver(WorldAudioEngine engine, AudioSource source, AudioClip clip)
        {
            lock (engine.Mixer.Gate)
            {
                source.Voice.Clip = clip;
            }
        }
    }
}

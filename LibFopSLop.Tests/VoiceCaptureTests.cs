using LibFopSLop.Client.Voice;
using LibFopSLop.Opus;

namespace LibFopSLop.Tests
{
    public sealed class VoiceCaptureTests
    {
        private const int Block = VoiceCaptureProcessor.BlockSize;

        private static float[] Tone(int samples, double hz, double amplitude, int offset = 0)
        {
            var result = new float[samples];
            for (var i = 0; i < samples; i++)
            {
                result[i] = (float)(amplitude * Math.Sin(2 * Math.PI * hz * (i + offset) / 48000));
            }

            return result;
        }

        private static float[] Noise(int samples, double amplitude, int seed)
        {
            var random = new Random(seed);
            var result = new float[samples];
            for (var i = 0; i < samples; i++)
            {
                result[i] = (float)(amplitude * ((random.NextDouble() * 2) - 1));
            }

            return result;
        }

        private static double Rms(ReadOnlySpan<float> samples)
        {
            var sum = 0.0;
            foreach (var sample in samples)
            {
                sum += sample * sample;
            }

            return Math.Sqrt(sum / Math.Max(1, samples.Length));
        }

        private static double Goertzel(ReadOnlySpan<float> samples, double hz)
        {
            var coefficient = 2 * Math.Cos(2 * Math.PI * hz / 48000);
            double s1 = 0, s2 = 0;
            foreach (var sample in samples)
            {
                var s0 = sample + (coefficient * s1) - s2;
                s2 = s1;
                s1 = s0;
            }

            return (s1 * s1) + (s2 * s2) - (coefficient * s1 * s2);
        }

        private static float[] Run(VoiceCaptureProcessor processor, float[] input)
        {
            var output = (float[])input.Clone();
            for (var offset = 0; offset + Block <= output.Length; offset += Block)
            {
                processor.Process(output.AsSpan(offset, Block));
            }

            return output;
        }

        [Fact]
        public void FftRoundTripsAndFindsTheBin()
        {
            var fft = new ComplexFft(1024);
            var re = new float[1024];
            var im = new float[1024];
            for (var i = 0; i < 1024; i++)
            {
                re[i] = MathF.Cos(2 * MathF.PI * 37 * i / 1024);
            }

            var original = (float[])re.Clone();
            fft.Forward(re, im);
            Assert.Equal(512, MathF.Sqrt((re[37] * re[37]) + (im[37] * im[37])), 1);
            Assert.True(MathF.Abs(re[36]) < 1e-2 && MathF.Abs(re[38]) < 1e-2);
            fft.Inverse(re, im);
            for (var i = 0; i < 1024; i++)
            {
                Assert.Equal(original[i], re[i], 1e-3);
            }
        }

        [Fact]
        public void HighPassRemovesRumbleAndKeepsSpeechBand()
        {
            var processor = new VoiceCaptureProcessor { NoiseSuppressionLevel = 0, AutomaticGainControl = false };
            var low = Run(processor, Tone(48000, 20, 0.5));
            processor.Reset();
            var speech = Run(processor, Tone(48000, 1000, 0.5));
            Assert.True(Rms(low.AsSpan(24000)) < 0.5 / Math.Sqrt(2) * 0.1, "20 Hz should drop by more than 20 dB");
            Assert.InRange(Rms(speech.AsSpan(24000)), 0.34, 0.37);
        }

        [Fact]
        public void NoiseSuppressionAttenuatesSteadyNoiseAndKeepsTheTone()
        {
            var processor = new VoiceCaptureProcessor { AutomaticGainControl = false, NoiseSuppressionLevel = 4 };
            // 1 s of noise to learn, 2 s of noise plus a tone 10 dB above it, then 1 s of noise again.
            var noise = Noise(48000 * 4, 0.03, 1);
            var tone = Tone(48000 * 2, 440, 0.1);
            var input = (float[])noise.Clone();
            for (var i = 0; i < tone.Length; i++)
            {
                input[48000 + i] += tone[i];
            }

            var output = Run(processor, input);
            // Noise-only stretch at the end: very high suppression is 21 dB (gain floor 0.09).
            var noiseIn = Rms(noise.AsSpan((48000 * 4) - 24000));
            var noiseOut = Rms(output.AsSpan((48000 * 4) - 24000));
            Assert.True(noiseOut < noiseIn * 0.2, $"noise {noiseIn:F4} -> {noiseOut:F4}");
            // The tone keeps most of its power while the noise around it falls (SNR improves).
            var segment = output.AsSpan(48000 + 24000, 48000);
            var inputSegment = input.AsSpan(48000 + 24000, 48000);
            var toneKept = Goertzel(segment, 440) / Goertzel(inputSegment, 440);
            Assert.True(toneKept > 0.5, $"tone power kept {toneKept:F2}");
        }

        [Fact]
        public void GainControlRaisesQuietSpeechAndLimitsLoudPeaks()
        {
            var processor = new VoiceCaptureProcessor { NoiseSuppressionLevel = 4 };
            // Quiet talk (-40 dBFS-ish tone bursts) over faint noise: AGC must bring it up, at most 6 dB/s.
            var input = Noise(48000 * 8, 0.0005, 2);
            for (var start = 48000; start < input.Length; start += 48000)
            {
                var burst = Tone(36000, 300, 0.014, start);
                for (var i = 0; i < burst.Length; i++)
                {
                    input[start + i] += burst[i];
                }
            }

            var output = Run(processor, input);
            var rmsIn = Rms(input.AsSpan(7 * 48000, 30000));
            var rmsOut = Rms(output.AsSpan(7 * 48000, 30000));
            Assert.True(rmsOut > rmsIn * 4, $"quiet speech {rmsIn:F4} -> {rmsOut:F4} (gain {processor.AdaptiveGainDb:F1} dB)");
            Assert.InRange(processor.AdaptiveGainDb, 15, 50);

            processor.Reset();
            var loud = Run(processor, Tone(48000, 300, 0.99));
            foreach (var sample in loud)
            {
                Assert.True(Math.Abs(sample) <= 0.8915f);
            }
        }

        [Fact]
        public void MuteRampsToSilenceAfterFiftyMillisecondsAndZeroesTheMeter()
        {
            var processor = new VoiceCaptureProcessor { NoiseSuppressionLevel = 0, AutomaticGainControl = false, HighPass = false };
            var block = new float[Block];
            for (var i = 0; i < 40; i++)
            {
                Tone(Block, 500, 0.5, i * Block).CopyTo(block, 0);
                processor.Process(block);
            }

            Assert.True(processor.Level > 0.5f, $"level {processor.Level}");
            processor.Gain = 0;
            var rms = new double[6];
            for (var i = 0; i < 6; i++)
            {
                Tone(Block, 500, 0.5, (40 + i) * Block).CopyTo(block, 0);
                processor.Process(block);
                rms[i] = Rms(block);
            }

            // 30 ms hold at full gain, 20 ms ramp, then silence (LLCustomProcessor).
            Assert.True(rms[0] > 0.3 && rms[2] > 0.3);
            Assert.True(rms[3] < rms[2] && rms[4] < rms[3]);
            Assert.Equal(0, rms[5], 6);
        }

        [Fact]
        public void MicrophoneEmitsOneMarkedTwentyMillisecondPacketStreamThatDecodes()
        {
            var packets = new List<byte[]>();
            var markers = new List<bool>();
            var microphone = new VoiceMicrophone((opus, samples, marker) =>
            {
                Assert.Equal(960, samples);
                packets.Add(opus.ToArray());
                markers.Add(marker);
            }) { Muted = false };
            var input = Tone(48000 * 2, 440, 0.2);
            // Odd capture chunk sizes, like a device's 10.x ms periods.
            var position = 0;
            var chunk = 0;
            while (position < input.Length)
            {
                var length = Math.Min(input.Length - position, 441 + (chunk++ * 37 % 300));
                microphone.Push(input.AsSpan(position, length));
                position += length;
            }

            Assert.Equal(100, packets.Count);
            Assert.True(markers[0]);
            Assert.DoesNotContain(true, markers.Skip(1));
            var decoder = new OpusDecoder(48000, 1);
            var pcm = new float[960];
            var decoded = new List<float>();
            foreach (var packet in packets)
            {
                Assert.Equal(960, decoder.Decode(packet, pcm, 960));
                decoded.AddRange(pcm);
            }

            var tail = decoded.ToArray().AsSpan(48000);
            Assert.True(Goertzel(tail, 440) > 100 * Goertzel(tail, 880), "decoded audio keeps the 440 Hz tone");
            Assert.True(microphone.Level > 0.3f);

            microphone.Reset();
            microphone.Push(input.AsSpan(0, 960));
            Assert.True(markers[^1], "a reset starts a new talk spurt");
        }

        [Fact]
        public void MutedMicrophoneSendsSilenceAndReportsNoLevel()
        {
            var peak = 0f;
            var decoder = new OpusDecoder(48000, 1);
            var pcm = new float[960];
            var microphone = new VoiceMicrophone((opus, _, _) =>
            {
                decoder.Decode(opus, pcm, 960);
                foreach (var sample in pcm)
                {
                    peak = Math.Max(peak, Math.Abs(sample));
                }
            });
            Assert.True(microphone.Muted);
            microphone.Push(Tone(48000, 440, 0.5));
            Assert.Equal(0, microphone.Level);
            Assert.True(peak < 1e-3f, $"peak {peak}");
        }

        [Fact]
        public void CaptureRestartKeepsTheLearntNoiseFloor()
        {
            var microphone = new VoiceMicrophone((_, _, _) => { }) { Muted = false };
            microphone.Push(Noise(48000 * 2, 0.02, 3));
            var noiseDbfs = microphone.Processor.NoiseLevelDbfs;
            Assert.InRange(noiseDbfs, -45, -30);
            // A push-to-talk restart must not relearn the first 500 ms (the talker's first words) as noise.
            microphone.Reset();
            microphone.Push(Tone(4800, 300, 0.1));
            Assert.InRange(microphone.Processor.NoiseLevelDbfs, noiseDbfs - 3, noiseDbfs + 3);

            microphone.ResetProcessing();
            microphone.Push(new float[480]);
            Assert.True(microphone.Processor.NoiseLevelDbfs < -100);
            Assert.Equal(15, microphone.Processor.AdaptiveGainDb, 1);
        }

        [Fact]
        public void SteadyStateMicrophoneDoesNotAllocate()
        {
            var microphone = new VoiceMicrophone((_, _, _) => { }) { Muted = false };
            var input = Tone(48000, 300, 0.3);
            microphone.Push(input);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 3; i++)
            {
                microphone.Push(input);
            }

            var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / 150;
            Assert.True(perFrame < 64, $"{perFrame} bytes per frame");
        }

        /// <summary>Runs 3 s of quiet room noise with a 4 ms broadband click at 2 s; returns click-window energy in and out.</summary>
        private static (double Input, double Output, long Suppressed) RunClick(bool keyPress, bool click, float[]? extra = null)
        {
            var processor = new VoiceCaptureProcessor { AutomaticGainControl = false, NoiseSuppressionLevel = 0 };
            processor.EchoCanceller.Enabled = false;
            var signal = Noise(48000 * 3, 0.002, 41);
            var clickAt = 48000 * 2;
            if (click)
            {
                var burst = Noise(192, 0.4, 42);
                for (var i = 0; i < burst.Length; i++)
                {
                    signal[clickAt + i] += burst[i] * (float)Math.Exp(-i / 48.0);
                }
            }

            if (extra is not null)
            {
                for (var i = 0; i < signal.Length; i++)
                {
                    signal[i] += extra[i];
                }
            }

            var output = new float[signal.Length];
            var block = new float[Block];
            for (var start = 0; start + Block <= signal.Length; start += Block)
            {
                if (keyPress && start == clickAt - Block)
                {
                    processor.NoteKeyPress();
                }

                signal.AsSpan(start, Block).CopyTo(block);
                processor.Process(block);
                block.CopyTo(output, start);
            }

            // The suppressor delays by one block; compare the 30 ms around the click.
            double input = 0, result = 0;
            for (var i = clickAt - Block; i < clickAt + (2 * Block); i++)
            {
                input += signal[i] * signal[i];
                result += output[i + Block] * output[i + Block];
            }

            return (input, result, processor.TransientsSuppressed);
        }

        [Fact]
        public void KeyClicksAreSuppressedOnlyWhenAKeyWasPressed()
        {
            var withKey = RunClick(keyPress: true, click: true);
            var withoutKey = RunClick(keyPress: false, click: true);
            var withKeyDb = 10 * Math.Log10(withKey.Input / withKey.Output);
            var withoutKeyDb = 10 * Math.Log10(withoutKey.Input / withoutKey.Output);
            Assert.True(withKeyDb > 15, $"click with key press reduced {withKeyDb:0.0} dB");
            Assert.True(Math.Abs(withoutKeyDb) < 1, $"click without key press changed {withoutKeyDb:0.0} dB");
            Assert.InRange(withKey.Suppressed, 1, 3);
            Assert.Equal(0, withoutKey.Suppressed);
        }

        [Fact]
        public void SpeechOnsetWhileTypingIsNotATransient()
        {
            // A voiced onset (harmonics of 150 Hz up to 3 kHz) starting with the key press: narrowband, not a click.
            var voiced = new float[48000 * 3];
            for (var i = 48000 * 2; i < voiced.Length; i++)
            {
                double sample = 0;
                for (var harmonic = 1; harmonic <= 20; harmonic++)
                {
                    sample += Math.Sin(2 * Math.PI * 150 * harmonic * i / 48000) / harmonic;
                }

                voiced[i] = (float)(0.1 * sample);
            }

            var result = RunClick(keyPress: true, click: false, voiced);
            Assert.Equal(0, result.Suppressed);
            Assert.True(Math.Abs(10 * Math.Log10(result.Input / result.Output)) < 1);
        }
    }
}

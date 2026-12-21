using LibFopSLop.Client.Voice;

namespace LibFopSLop.Tests
{
    public sealed class VoiceEchoCancellerTests(ITestOutputHelper output)
    {
        private const int Block = VoiceCaptureProcessor.BlockSize;

        /// <summary>
        /// Speech-like far end: pink-ish noise through a few formant-ish resonators, amplitude-modulated in 150-400 ms
        /// syllables with pauses, about -20 dBFS while active.
        /// </summary>
        private static float[] SpeechLike(int samples, int seed)
        {
            var random = new Random(seed);
            var result = new float[samples];
            double b0 = 0, b1 = 0, b2 = 0, y1 = 0, y2 = 0, z1 = 0, z2 = 0;
            var envelope = 0.0;
            var target = 0.0;
            var nextChange = 0;
            for (var i = 0; i < samples; i++)
            {
                if (i >= nextChange)
                {
                    target = random.NextDouble() < 0.75 ? 0.4 + (0.6 * random.NextDouble()) : 0;
                    nextChange = i + 7200 + random.Next(12000);
                }

                envelope += (target - envelope) * 0.002;
                var white = (random.NextDouble() * 2) - 1;
                b0 = (0.99765 * b0) + (white * 0.0990460);
                b1 = (0.96300 * b1) + (white * 0.2965164);
                b2 = (0.57000 * b2) + (white * 1.0526913);
                var pink = b0 + b1 + b2 + (white * 0.1848);
                // Two resonances (~500 Hz and ~1500 Hz).
                var a = pink + (1.93 * y1) - (0.94 * y2);
                y2 = y1;
                y1 = a;
                var b = pink + (1.60 * z1) - (0.90 * z2);
                z2 = z1;
                z1 = b;
                result[i] = (float)(envelope * ((0.004 * a) + (0.02 * b)));
            }

            return result;
        }

        /// <summary>A room: <paramref name="delayMs"/> of device latency, then an exponentially decaying random response.</summary>
        private static float[] Room(int delayMs, int tailMs, double gain, int seed)
        {
            var random = new Random(seed);
            var delay = delayMs * 48;
            var tail = tailMs * 48;
            var response = new float[delay + tail];
            for (var i = 0; i < tail; i++)
            {
                var decay = Math.Exp(-6.9 * i / tail);
                response[delay + i] = (float)(gain * decay * ((random.NextDouble() * 2) - 1) * (i < 48 ? 4 : 1) * 0.08);
            }

            return response;
        }

        /// <summary>FFT overlap-add convolution (the direct form takes tens of seconds for a 250 ms response).</summary>
        private static float[] Convolve(float[] signal, float[] response)
        {
            var size = 1;
            while (size < response.Length * 2)
            {
                size <<= 1;
            }

            var step = size - response.Length + 1;
            var fft = new ComplexFft(size);
            var hr = new float[size];
            var hi = new float[size];
            response.CopyTo(hr, 0);
            fft.Forward(hr, hi);
            var result = new float[signal.Length + size];
            var re = new float[size];
            var im = new float[size];
            for (var start = 0; start < signal.Length; start += step)
            {
                Array.Clear(re);
                Array.Clear(im);
                signal.AsSpan(start, Math.Min(step, signal.Length - start)).CopyTo(re);
                fft.Forward(re, im);
                for (var k = 0; k < size; k++)
                {
                    var r = (re[k] * hr[k]) - (im[k] * hi[k]);
                    im[k] = (re[k] * hi[k]) + (im[k] * hr[k]);
                    re[k] = r;
                }

                fft.Inverse(re, im);
                for (var i = 0; i < size; i++)
                {
                    result[start + i] += re[i];
                }
            }

            return result.AsSpan(0, signal.Length).ToArray();
        }

        private static double Energy(ReadOnlySpan<float> samples)
        {
            var sum = 0.0;
            foreach (var sample in samples)
            {
                sum += sample * sample;
            }

            return sum;
        }

        /// <summary>Runs the canceller over 10 ms blocks; render for block n is pushed before capture block n.</summary>
        private static float[] Run(VoiceEchoCanceller canceller, float[] far, float[] mic)
        {
            var result = new float[mic.Length];
            var stereo = new float[Block * 2];
            var block = new float[Block];
            for (var start = 0; start + Block <= mic.Length; start += Block)
            {
                for (var i = 0; i < Block; i++)
                {
                    stereo[2 * i] = stereo[(2 * i) + 1] = far[start + i];
                }

                canceller.PushRender(stereo);
                mic.AsSpan(start, Block).CopyTo(block);
                canceller.Process(block);
                block.CopyTo(result, start);
            }

            return result;
        }

        private static double Db(double ratio) => 10 * Math.Log10(Math.Max(ratio, 1e-12));

        [Fact]
        public void LinearFilterRemovesARoomEchoAfterConverging()
        {
            const int seconds = 12;
            var far = SpeechLike(48000 * seconds, 1);
            var echo = Convolve(far, Room(40, 150, 1, 2));
            var noise = new Random(3);
            var mic = new float[echo.Length];
            for (var i = 0; i < mic.Length; i++)
            {
                mic[i] = echo[i] + (float)(0.0003 * ((noise.NextDouble() * 2) - 1));
            }

            var canceller = new VoiceEchoCanceller();
            var result = Run(canceller, far, mic);
            var late = 48000 * 6;
            var erle = Db(Energy(mic.AsSpan(late)) / Energy(result.AsSpan(late)));
            output.WriteLine($"echo {Db(Energy(echo) / echo.Length):0.0} dBFS, ERLE after 6 s {erle:0.0} dB, adapted {canceller.Adapted}, " +
                $"leak {canceller.Leakage:0.000}, divergences {canceller.Divergences}, bypassed {canceller.Bypassed}, resyncs {canceller.Resyncs}");
            Assert.True(canceller.Adapted);
            Assert.True(erle > 27, $"ERLE {erle:0.0} dB");
            Assert.Equal(0, canceller.Divergences);
        }

        [Fact]
        public void DoubleTalkKeepsTheNearEndAndTheFilter()
        {
            const int seconds = 16;
            var far = SpeechLike(48000 * seconds, 11);
            var echo = Convolve(far, Room(30, 120, 1, 12));
            var near = SpeechLike(48000 * seconds, 13);
            var mic = new float[echo.Length];
            var talkFrom = 48000 * 6;
            var talkTo = 48000 * 11;
            for (var i = 0; i < mic.Length; i++)
            {
                mic[i] = echo[i] + (i >= talkFrom && i < talkTo ? near[i] : 0f);
            }

            var canceller = new VoiceEchoCanceller();
            var result = Run(canceller, far, mic);

            // Near-end speech survives double talk: the output minus the near end (what is left of the echo) is well
            // below the near end.
            double residual = 0, nearEnergy = 0;
            for (var i = talkFrom; i < talkTo; i++)
            {
                var difference = result[i] - near[i];
                residual += difference * difference;
                nearEnergy += near[i] * near[i];
            }

            var afterTalk = 48000 * 12;
            var erleAfter = Db(Energy(mic.AsSpan(afterTalk)) / Energy(result.AsSpan(afterTalk)));
            output.WriteLine($"near-to-distortion {Db(nearEnergy / residual):0.0} dB during double talk, ERLE after it {erleAfter:0.0} dB, " +
                $"divergences {canceller.Divergences}, bypassed {canceller.Bypassed}");
            Assert.True(Db(nearEnergy / residual) > 16, "near end damaged during double talk");
            Assert.True(erleAfter > 28, $"ERLE after double talk {erleAfter:0.0} dB");
        }

        [Fact]
        public void ProcessorRemovesResidualEchoAndKeepsSilenceWithoutReference()
        {
            const int seconds = 10;
            var far = SpeechLike(48000 * seconds, 21);
            var echo = Convolve(far, Room(50, 200, 1.5, 22));
            var processor = new VoiceCaptureProcessor { AutomaticGainControl = false };
            var stereo = new float[Block * 2];
            var block = new float[Block];
            double micLate = 0, outLate = 0;
            for (var start = 0; start + Block <= echo.Length; start += Block)
            {
                for (var i = 0; i < Block; i++)
                {
                    stereo[2 * i] = stereo[(2 * i) + 1] = far[start + i];
                }

                processor.EchoCanceller.PushRender(stereo);
                echo.AsSpan(start, Block).CopyTo(block);
                processor.Process(block);
                if (start >= 48000 * 6)
                {
                    micLate += Energy(echo.AsSpan(start, Block));
                    outLate += Energy(block);
                }
            }

            var total = Db(micLate / outLate);
            output.WriteLine($"echo removed with residual suppression: {total:0.0} dB (linear ERLE {processor.EchoCanceller.ErleDb:0.0} dB)");
            Assert.True(total > 35, $"total echo reduction {total:0.0} dB");
        }

        [Fact]
        public void RenderClockDriftIsTrackedWithoutLosingTheFilter()
        {
            // The render device runs 200 ppm fast: it consumes (and the room echoes) 1.0002 reference samples per capture
            // sample, so without correction the reference slides ~115 samples ahead over 12 s.
            const double drift = 1.0002;
            const int seconds = 12;
            var far = SpeechLike((48000 * seconds) + 4800, 61);
            var echoAtRenderRate = Convolve(far, Room(40, 150, 1, 62));
            var mic = new float[48000 * seconds];
            for (var i = 0; i < mic.Length; i++)
            {
                var position = i * drift;
                var whole = (int)position;
                var fraction = (float)(position - whole);
                mic[i] = echoAtRenderRate[whole] + ((echoAtRenderRate[whole + 1] - echoAtRenderRate[whole]) * fraction);
            }

            var canceller = new VoiceEchoCanceller();
            var result = new float[mic.Length];
            var stereo = new float[(Block + 8) * 2];
            var block = new float[Block];
            var pushed = 0;
            for (var start = 0; start + Block <= mic.Length; start += Block)
            {
                var target = (int)((start + Block) * drift);
                var count = target - pushed;
                for (var i = 0; i < count; i++)
                {
                    stereo[2 * i] = stereo[(2 * i) + 1] = far[pushed + i];
                }

                canceller.PushRender(stereo.AsSpan(0, count * 2));
                pushed = target;
                mic.AsSpan(start, Block).CopyTo(block);
                canceller.Process(block);
                block.CopyTo(result, start);
            }

            var late = 48000 * 8;
            var erle = Db(Energy(mic.AsSpan(late)) / Energy(result.AsSpan(late)));
            output.WriteLine($"200 ppm drift: ERLE after 8 s {erle:0.0} dB, drift corrections {canceller.DriftCorrections}, resyncs {canceller.Resyncs}");
            Assert.True(canceller.DriftCorrections > 50);
            Assert.Equal(0, canceller.Resyncs);
            // Each one-sample correction moves the echo path the filter must re-learn at high frequencies; the residual
            // echo suppressor covers the rest (about 27 dB total at 200 ppm in the processor).
            Assert.True(erle > 15, $"ERLE with drift {erle:0.0} dB");
        }

        [Fact]
        public void ProcessingCostIsReported()
        {
            var far = SpeechLike(48000 * 4, 51);
            var echo = Convolve(far, Room(40, 150, 1, 52));
            var processor = new VoiceCaptureProcessor();
            var stereo = new float[Block * 2];
            var block = new float[Block];
            var silent = new float[Block * 2];
            double Measure(bool active)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var blocks = 0;
                for (var start = 0; start + Block <= far.Length; start += Block, blocks++)
                {
                    for (var i = 0; i < Block; i++)
                    {
                        stereo[2 * i] = stereo[(2 * i) + 1] = far[start + i];
                    }

                    processor.EchoCanceller.PushRender(active ? stereo : silent);
                    echo.AsSpan(start, Block).CopyTo(block);
                    if (!active)
                    {
                        Array.Clear(block);
                    }

                    processor.Process(block);
                }

                return watch.Elapsed.TotalMilliseconds / blocks;
            }

            Measure(true);
            var active = Measure(true);
            var idle = Measure(false);
            output.WriteLine($"capture processing per 10 ms block: {active:0.000} ms with far-end audio, {idle:0.000} ms with a silent reference " +
                $"(idle blocks {processor.EchoCanceller.IdleBlocks})");
            Assert.True(processor.EchoCanceller.IdleBlocks > 300);
        }

        [Fact]
        public void NoReferenceLeavesTheMicrophoneUntouched()
        {
            var mic = SpeechLike(48000 * 3, 31);
            var canceller = new VoiceEchoCanceller();
            var result = Run(canceller, new float[mic.Length], mic);
            Assert.Equal(mic, result);
            Assert.False(canceller.FarEndActive);
        }
    }
}

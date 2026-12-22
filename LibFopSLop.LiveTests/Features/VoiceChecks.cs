using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Client.Voice;
using LibFopSLop.WebRtc;

namespace LibFopSLop.LiveTests.Features
{
    /// <summary>
    /// voice-provision: sends a WebRTC offer to ProvisionVoiceAccountRequest for the region's spatial channel and
    /// reports what the voice server answered (transport parameters and candidates), then sends the end-of-candidates
    /// marker and the logout break. The ICE password and viewer_session are never printed.
    /// </summary>
    internal static class VoiceChecks
    {
        public static async Task RunAsync(SecondLifeClient client, CancellationToken token)
        {
            using var identity = DtlsIdentity.Create();
            var (ufrag, password) = SessionDescription.CreateIceCredentials();
            var offer = SessionDescription.WriteOffer(ufrag, password, identity.Fingerprint, (uint)Random.Shared.Next(1, int.MaxValue));
            var parcel = client.Parcels.Current?.LocalId;
            var result = await client.Voice.ProvisionLocalAsync(offer, parcel, token);
            if (result.Succeeded == false)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-provision", code = "ProvisionFailed", status = result.Status, error = result.Error }));
                throw new LiveCheckException("VoiceProvisionFailed");
            }

            var answer = SessionDescription.Parse(result.AnswerSdp!);
            var redacted = string.Join("\n", result.AnswerSdp!.Split('\n').Select(line => line.StartsWith("a=ice-pwd:", StringComparison.Ordinal) ? "a=ice-pwd:<redacted>" : line.TrimEnd('\r')));
            var signalingStatus = await client.Voice.SendCandidatesAsync(result.ViewerSession!, [], token);
            var breakStatus = await client.Voice.BreakAsync(result.ViewerSession!, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "voice-provision",
                code = "AnswerReceived",
                status = result.Status,
                parcel,
                setup = answer.Setup,
                iceLite = answer.IceLite,
                ufragLength = answer.IceUfrag.Length,
                fingerprintAlgorithm = answer.FingerprintAlgorithm,
                opusPayload = answer.OpusPayload,
                sctpPort = answer.SctpPort,
                maxMessageSize = answer.MaxMessageSize,
                mids = answer.Mids,
                candidates = answer.Candidates.Select(candidate => candidate.ToString()),
                remoteSsrc = answer.RemoteAudioSsrc,
                signalingStatus,
                breakStatus,
            }));
            Console.WriteLine("ANSWER-SDP-BEGIN\n" + redacted + "\nANSWER-SDP-END");
        }

        /// <summary>
        /// voice-ice: provisions with our host candidates, trickles them, runs ICE checks against the server's UDP
        /// candidate and waits for the server's first DTLS flight (the answer is setup:active, so it sends ClientHello).
        /// Prints the ClientHello's cipher suites and extensions to size the DTLS server work.
        /// </summary>
        public static async Task RunIceAsync(SecondLifeClient client, CancellationToken token)
        {
            using var identity = DtlsIdentity.Create();
            var (ufrag, password) = SessionDescription.CreateIceCredentials();
            using var ice = new IceTransport(ufrag, password);
            var hosts = ice.GetHostCandidates();
            var offer = SessionDescription.WriteOffer(ufrag, password, identity.Fingerprint, (uint)Random.Shared.Next(1, int.MaxValue), hosts);
            var result = await client.Voice.ProvisionLocalAsync(offer, client.Parcels.Current?.LocalId, token);
            if (result.Succeeded == false)
            {
                throw new LiveCheckException("VoiceProvisionFailed");
            }

            var answer = SessionDescription.Parse(result.AnswerSdp!);
            var trickle = hosts.Select(candidate => new VoiceIceCandidate("0", 0, candidate.ToString())).ToArray();
            var trickleStatus = await client.Voice.SendCandidatesAsync(result.ViewerSession!, trickle, token);
            var completeStatus = await client.Voice.SendCandidatesAsync(result.ViewerSession!, [], token);
            using var dtls = new DtlsTransport(identity, answer.Fingerprint, packet => ice.Send(packet.Span));
            var dtlsRecords = 0;
            var rtpPackets = 0;
            var appPackets = 0;
            byte[]? firstApp = null;
            ice.DtlsReceived = packet =>
            {
                Interlocked.Increment(ref dtlsRecords);
                dtls.Receive(packet.Span);
            };
            ice.RtpReceived = _ => Interlocked.Increment(ref rtpPackets);
            dtls.ApplicationData = packet =>
            {
                firstApp ??= packet.ToArray();
                Interlocked.Increment(ref appPackets);
            };
            var started = System.Diagnostics.Stopwatch.StartNew();
            string code;
            System.Net.IPEndPoint? selected = null;
            long iceMs = 0, dtlsMs = 0;
            try
            {
                selected = await ice.ConnectAsync(answer.IceUfrag, answer.IcePassword, answer.Candidates, token).WaitAsync(TimeSpan.FromSeconds(15), token);
                iceMs = started.ElapsedMilliseconds;
                await dtls.Connected.WaitAsync(TimeSpan.FromSeconds(10), token);
                dtlsMs = started.ElapsedMilliseconds;
                code = "DtlsConnected";
                await Task.Delay(3000, token);
            }
            catch (TimeoutException)
            {
                code = selected is null ? "IceTimeout" : "DtlsTimeout";
            }
            catch (DtlsException error)
            {
                code = "DtlsFailed";
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-dtls", code, reason = error.Message }));
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "voice-ice",
                code,
                hosts = hosts.Count,
                trickleStatus,
                completeStatus,
                localPort = ice.LocalPort,
                selected = selected?.ToString(),
                mapped = ice.MappedAddress?.ToString(),
                checks = ice.ChecksSent,
                received = ice.PacketsReceived,
                iceMs,
                dtlsMs,
                dtlsRecords,
                dtlsFailure = dtls.FailureReason,
                srtpProfile = dtls.SrtpKeys?.Profile,
                rtpPackets,
                appPackets,
                firstApp = firstApp is null ? null : Convert.ToHexString(firstApp.AsSpan(0, Math.Min(64, firstApp.Length))),
            }));
            await client.Voice.BreakAsync(result.ViewerSession!, token);
            if (code != "DtlsConnected")
            {
                throw new LiveCheckException(code);
            }
        }

        /// <summary>The data-channel position update (llvoicewebrtc.cpp:1318-1355): global centimetres, quaternion x100.</summary>
        internal static string PositionJson(AvatarLocation location)
        {
            var x = (long)(location.GlobalX * 100);
            var y = (long)(location.GlobalY * 100);
            var z = (long)((location.Position.Z + 1) * 100);
            return $"{{\"sp\":{{\"x\":{x},\"y\":{y},\"z\":{z}}},\"sh\":{{\"x\":0,\"y\":0,\"z\":0,\"w\":100}},\"lp\":{{\"x\":{x},\"y\":{y},\"z\":{z}}},\"lh\":{{\"x\":0,\"y\":0,\"z\":0,\"w\":100}}}}";
        }

        private static async Task<(WebRtcVoiceTransport Transport, LibFopSLop.Protocol.LlsdXml.Value Session)> ConnectVoiceAsync(SecondLifeClient client, CancellationToken token)
        {
            var transport = new WebRtcVoiceTransport();
            VoiceProvisionResult? result = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    result = await client.Voice.ProvisionSpatialAsync(transport.Offer, token);
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-channel", channel = client.Voice.SpatialChannel.Kind, parcel = client.Parcels.Current?.LocalId, parcelFlags = client.Parcels.Current?.ParcelFlags }));
                    if (result.Succeeded)
                    {
                        break;
                    }

                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-provision-retry", attempt, status = result.Status, error = result.Error }));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-provision-retry", attempt, error = error.GetType().Name + ": " + error.Message }));
                }

                await Task.Delay(2000, token);
            }

            if (result?.Succeeded != true)
            {
                transport.Dispose();
                throw new LiveCheckException("VoiceProvisionFailed");
            }

            await client.Voice.SendCandidatesAsync(result.ViewerSession!, transport.LocalCandidates.Select(candidate => new VoiceIceCandidate("0", 0, candidate.ToString())).ToArray(), token);
            await client.Voice.SendCandidatesAsync(result.ViewerSession!, [], token);
            await transport.ConnectAsync(result.AnswerSdp!, token);
            transport.SendData("{\"j\":{\"p\":true}}");
            if (client.Avatar.Location is { } location)
            {
                transport.SendData(PositionJson(location));
            }

            return (transport, result.ViewerSession!);
        }

        /// <summary>
        /// voice-listen: both bots join spatial voice; the second talks through our Opus encoder (48 kHz mono VOIP,
        /// complexity 9): 3 s of a 330 Hz tone, then 3 s at 660 Hz. Reports the data-channel JSON the first receives, the RTP
        /// it decrypts, and what the viewer's receive pipeline (VoicePlayback) decodes from the server's mix. Passes only
        /// if the decoded audio carries the sent pitches in order, so the server accepted and re-mixed our encoder output.
        /// </summary>
        public static async Task RunListenAsync(SecondLifeClient listener, SecondLifeClient speaker, CancellationToken token)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var (listen, listenSession) = await ConnectVoiceAsync(listener, token);
            var connectMs = started.ElapsedMilliseconds;
            var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var ssrcs = new System.Collections.Concurrent.ConcurrentDictionary<uint, int>();
            var payloadSizes = new System.Collections.Concurrent.ConcurrentQueue<int>();
            var tocs = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            var capture = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
            listen.DataReceived += json => messages.Enqueue(json);
            // Consecutive-arrival deltas "seq/timestamp" (e.g. "1/960" is back-to-back 20 ms frames).
            var deltas = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
            (ushort Seq, uint Timestamp)? previous = null;
            listen.AudioReceived += packet =>
            {
                if (previous is { } last)
                {
                    deltas.AddOrUpdate($"{(ushort)(packet.Sequence - last.Seq)}/{packet.Timestamp - last.Timestamp}", 1, (_, count) => count + 1);
                }

                previous = (packet.Sequence, packet.Timestamp);
                ssrcs.AddOrUpdate(packet.Ssrc, 1, (_, count) => count + 1);
                if (packet.Payload.Length > 0)
                {
                    tocs.AddOrUpdate(packet.Payload.Span[0].ToString("X2"), 1, (_, count) => count + 1);
                    capture.Enqueue(packet.Payload.ToArray());
                }

                if (payloadSizes.Count < 20)
                {
                    payloadSizes.Enqueue(packet.Payload.Length);
                }
            };
            // The receive pipeline the viewer uses: jitter buffer + Opus decoder, pulled in real time by a 20 ms clock.
            var playback = new VoicePlayback();
            var recorder = new RecordingSource(playback, true);
            listen.AudioReceived += playback.Push;
            using var clockDevice = new NullVoiceAudioDevice();
            clockDevice.StartPlayback(recorder);
            var (talk, talkSession) = await ConnectVoiceAsync(speaker, token);
            var encoder = new LibFopSLop.Opus.OpusEncoder(48000, 1, LibFopSLop.Opus.OpusApplication.Voip) { Bitrate = 32000, Complexity = 9 };
            var tone = new float[960];
            var encoded = new byte[1275];
            var sentTocs = new Dictionary<string, int>();
            var encodeTicks = 0L;
            // Paced from a stopwatch: Task.Delay(20) ticks at ~31 ms on Windows, which makes the server mixer skip ticks
            // (sequence gaps of 2 with 40 ms timestamp steps that the listener must conceal).
            var pace = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; frame < 300; frame++)
            {
                while (pace.Elapsed.TotalMilliseconds < frame * 20.0)
                {
                    await Task.Delay(1, token);
                }

                var frequency = frame < 150 ? LowToneHz : HighToneHz;
                for (var i = 0; i < tone.Length; i++)
                {
                    var t = ((frame * 960) + i) / 48000.0;
                    // A slow 4 Hz swell keeps the server's voice activity detection treating it as talk.
                    tone[i] = (float)(0.3 * (0.75 + (0.25 * Math.Sin(2 * Math.PI * 4 * t))) * Math.Sin(2 * Math.PI * frequency * t));
                }

                var encodeStart = System.Diagnostics.Stopwatch.GetTimestamp();
                var length = encoder.EncodeFloat(tone, 960, encoded);
                encodeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - encodeStart;
                if (length <= 0)
                {
                    throw new LiveCheckException($"EncodeFailed{length}");
                }

                var toc = encoded[0].ToString("X2");
                sentTocs[toc] = sentTocs.GetValueOrDefault(toc) + 1;
                talk.SendAudio(encoded.AsSpan(0, length), 960, frame == 0);
                if (frame % 50 == 0 && listener.Avatar.Location is { } location)
                {
                    listen.SendData(PositionJson(location));
                }
            }

            await Task.Delay(300, token);
            clockDevice.StopPlayback();
            var playbackStats = playback.Stats;
            var (lowRatio, highRatio) = recorder.ToneRatios(LowToneHz, HighToneHz);
            // V4b: wait for the server's reception report on the speaker's stream to carry a round trip (it needs our SR).
            await WaitAsync(() => talk.RemoteReport?.RoundTripMs is not null, 8, token);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "voice-listen",
                code = listen.DataChannelOpen ? "DataChannelOpen" : "NoDataChannel",
                connectMs,
                remote = listen.Remote?.ToString(),
                listenerId = listener.Avatar.Id,
                speakerId = speaker.Avatar.Id,
                dataMessages = listen.DataMessagesReceived,
                rtpReceived = listen.RtpReceived,
                rtpRejected = listen.RtpRejected,
                rtcpReceived = listen.RtcpReceived,
                speakerRtpSent = talk.RtpSent,
                speakerRtpReceived = talk.RtpReceived,
                ssrcs = ssrcs.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value),
                payloadSizes,
                tocs,
                sentTocs,
                rtcp = new
                {
                    speakerSent = talk.RtcpSent,
                    speakerReceived = talk.RtcpReceived,
                    listenerSent = listen.RtcpSent,
                    uplink = talk.RemoteReport is { } uplink ? new { lossPercent = Math.Round(uplink.FractionLost * 100, 1), uplink.CumulativeLost, uplink.HighestSequence, jitterMs = Math.Round(uplink.JitterMs, 2), rttMs = uplink.RoundTripMs is { } rtt ? Math.Round(rtt, 1) : (double?)null } : null,
                    downlink = listen.LastLocalReport is { } downlink ? new { lossPercent = Math.Round(downlink.FractionLost / 2.56, 1), downlink.CumulativeLost, downlink.HighestSequence, jitterMs = Math.Round(downlink.Jitter / 48.0, 2), hasLsr = downlink.LastSenderReport != 0 } : null,
                    listenerUplinkSeen = listen.RemoteReport is not null,
                },
                encodeMsPerFrame = Math.Round(encodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / 300, 3),
                toneRatioFirst = Math.Round(lowRatio, 2),
                toneRatioLast = Math.Round(highRatio, 2),
                deltas = deltas.OrderByDescending(pair => pair.Value).Take(12).ToDictionary(pair => pair.Key, pair => pair.Value),
                playback = new
                {
                    playbackStats.PacketsReceived,
                    playbackStats.Lost,
                    playbackStats.Late,
                    playbackStats.FecRecovered,
                    playbackStats.Concealed,
                    playbackStats.Underruns,
                    playbackStats.Trimmed,
                    playbackStats.DecodeErrors,
                    playbackStats.TargetDelayMs,
                    JitterMs = Math.Round(playbackStats.JitterMs, 2),
                    decodedSeconds = recorder.Frames / 48000.0,
                    audibleSeconds = recorder.AudibleFrames / 48000.0,
                    maxRms = Math.Round(recorder.MaxRms, 4),
                },
            }));
            if (Environment.GetEnvironmentVariable("LIBFOPSLOP_VOICE_WAV") is { Length: > 0 } wavPath)
            {
                recorder.WriteWav(wavPath);
            }
            if (Environment.GetEnvironmentVariable("LIBFOPSLOP_VOICE_CAPTURE") is { Length: > 0 } capturePath)
            {
                // Length-prefixed Opus payloads for offline decoder checks.
                using var file = File.Create(capturePath);
                foreach (var payload in capture)
                {
                    file.Write(BitConverter.GetBytes(payload.Length));
                    file.Write(payload);
                }
            }

            foreach (var message in messages.Take(40))
            {
                Console.WriteLine("DATA " + message);
            }

            await listener.Voice.BreakAsync(listenSession, token);
            await speaker.Voice.BreakAsync(talkSession, token);
            talk.Dispose();
            listen.Dispose();
            if (messages.IsEmpty)
            {
                throw new LiveCheckException("NoVoiceData");
            }

            if (listen.RtpReceived > 0 && recorder.AudibleFrames == 0)
            {
                throw new LiveCheckException("NoDecodedAudio");
            }

            // The first third of the audible audio must be dominated by the low tone, the last third by the high one.
            if (lowRatio < 4 || highRatio < 4)
            {
                throw new LiveCheckException($"ToneMismatch first={lowRatio:F2} last={highRatio:F2}");
            }
        }

        private const double LowToneHz = 330;
        private const double HighToneHz = 660;

        /// <summary>
        /// voice-session: the listener runs the viewer's <see cref="VoiceSession"/> (provision, join, position loop,
        /// participant parsing, playback); the speaker joins with a raw transport and talks for 6 s, goes quiet, then
        /// leaves. Passes when the session is up, sees the speaker join, speak, stop and leave, and decodes audible audio.
        /// </summary>
        public static async Task RunSessionAsync(SecondLifeClient listener, SecondLifeClient speaker, CancellationToken token)
        {
            await using var session = new VoiceSession(listener);
            var recorder = new RecordingSource(session.Playback, false);
            using var clockDevice = new NullVoiceAudioDevice();
            clockDevice.StartPlayback(recorder);
            var speakerId = speaker.Avatar.Id;
            var timeline = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var started = System.Diagnostics.Stopwatch.StartNew();
            string? last = null;
            session.Changed += () =>
            {
                VoiceParticipantState? them = session.Participants.Where(participant => participant.AgentId == speakerId).Select(participant => (VoiceParticipantState?)participant).FirstOrDefault();
                var line = $"{session.State}|{(them is null ? "absent" : them.Value.IsSpeaking ? "speaking" : "present")}";
                if (line != last)
                {
                    last = line;
                    timeline.Enqueue($"{started.ElapsedMilliseconds}ms {line}");
                }
            };
            session.Start();
            var upDeadline = DateTime.UtcNow.AddSeconds(30);
            while (session.State != VoiceConnectionState.Up && DateTime.UtcNow < upDeadline)
            {
                await Task.Delay(100, token);
            }

            var upMs = started.ElapsedMilliseconds;
            var (talk, talkSession) = await ConnectVoiceAsync(speaker, token);
            var sawJoin = await WaitAsync(() => session.Participants.Any(participant => participant.AgentId == speakerId), 10, token);
            var noise = new byte[80];
            noise[0] = 0xF8;
            var sawSpeaking = false;
            var pace = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; frame < 300; frame++)
            {
                while (pace.Elapsed.TotalMilliseconds < frame * 20.0)
                {
                    await Task.Delay(1, token);
                }

                Random.Shared.NextBytes(noise.AsSpan(1));
                talk.SendAudio(noise, 960, frame == 0);
                sawSpeaking |= session.Participants.Any(participant => participant.AgentId == speakerId && participant.IsSpeaking);
            }

            var sawQuiet = await WaitAsync(() => session.Participants.Any(participant => participant.AgentId == speakerId && !participant.IsSpeaking), 5, token);
            await speaker.Voice.BreakAsync(talkSession, token);
            talk.Dispose();
            var sawLeave = await WaitAsync(() => session.Participants.All(participant => participant.AgentId != speakerId), 10, token);
            var participants = session.Participants;
            var stats = session.Playback.Stats;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "voice-session",
                state = session.State.ToString(),
                channel = session.ChannelKind,
                upMs,
                session.ServerVersion,
                session.Connects,
                session.Failures,
                session.LastError,
                session.PositionUpdatesSent,
                sawJoin,
                sawSpeaking,
                sawQuiet,
                sawLeave,
                participants = participants.Count,
                selfListed = participants.Any(participant => participant.IsSelf),
                stats.PacketsReceived,
                stats.Lost,
                stats.Concealed,
                audibleSeconds = recorder.AudibleFrames / 48000.0,
                maxRms = Math.Round(recorder.MaxRms, 4),
                timeline,
            }));
            await session.StopAsync();
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "voice-session-stop", state = session.State.ToString() }));
            if (!sawJoin || !sawSpeaking || !sawQuiet || !sawLeave || recorder.AudibleFrames < 48000 * 3)
            {
                throw new LiveCheckException("VoiceSessionIncomplete");
            }
        }

        /// <summary>gui-peer-voice: joins spatial voice and sends two 6 s bursts of loud noise frames, 3 s apart.</summary>
        public static async Task RunPeerTalkAsync(SecondLifeClient speaker, CancellationToken token)
        {
            var (talk, talkSession) = await ConnectVoiceAsync(speaker, token);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice", code = "Joined", speakerId = speaker.Avatar.Id }));
            await Task.Delay(3000, token);
            var noise = new byte[80];
            noise[0] = 0xF8;
            // LIBFOPSLOP_PEER_TALK_BURSTS: more 6 s bursts for longer viewer checks (mute, indicators).
            var bursts = int.TryParse(Environment.GetEnvironmentVariable("LIBFOPSLOP_PEER_TALK_BURSTS"), out var configured) ? Math.Clamp(configured, 1, 50) : 2;
            // The frames are paced on a dedicated Highest-priority thread: a thread-pool Task.Delay loop on the same laptop
            // as a busy viewer sent late and made the server mix skip ticks, which looked like loss on the viewer (V14).
            var maxLateMs = 0.0;
            for (var burst = 0; burst < bursts; burst++)
            {
                var sender = new Thread(() =>
                {
                    var pace = System.Diagnostics.Stopwatch.StartNew();
                    for (var frame = 0; frame < 300 && token.IsCancellationRequested == false; frame++)
                    {
                        double remaining;
                        while ((remaining = (frame * 20.0) - pace.Elapsed.TotalMilliseconds) > 0)
                        {
                            Thread.Sleep(remaining > 2 ? 1 : 0);
                        }

                        maxLateMs = Math.Max(maxLateMs, -remaining);
                        Random.Shared.NextBytes(noise.AsSpan(1));
                        talk.SendAudio(noise, 960, frame == 0);
                    }
                })
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Highest,
                    Name = "Peer voice sender",
                };
                sender.Start();
                await Task.Run(sender.Join, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice", code = "BurstSent", burst, maxLateMs = Math.Round(maxLateMs, 1) }));
                maxLateMs = 0;
                await Task.Delay(3000, token);
            }

            await speaker.Voice.BreakAsync(talkSession, token);
            talk.Dispose();
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice", code = "Left", rtpSent = talk.RtpSent }));
        }

        /// <summary>
        /// gui-peer-voice-hear (V9): the peer joins spatial voice and listens for 40 s while the GUI session talks. Reports the
        /// dominant pitch (100-2000 Hz, 10 Hz steps) of each audible second it decodes from the server mix, and the speaking
        /// flags the server sent about other agents, so a viewer talking a 330 Hz then a 660 Hz test tone shows up as such.
        /// </summary>
        public static async Task RunPeerHearAsync(SecondLifeClient listener, CancellationToken token)
        {
            var (listen, listenSession) = await ConnectVoiceAsync(listener, token);
            var speaking = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var self = listener.Avatar.Id.ToString();
            listen.DataReceived += json =>
            {
                if (json.Contains("\"v\":true", StringComparison.Ordinal) && !json.Contains(self, StringComparison.Ordinal))
                {
                    speaking.Enqueue(json.Length > 120 ? json[..120] : json);
                }
            };
            var playback = new VoicePlayback();
            var recorder = new RecordingSource(playback, true);
            listen.AudioReceived += playback.Push;
            using var clockDevice = new NullVoiceAudioDevice();
            clockDevice.StartPlayback(recorder);
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice-hear", code = "Listening", listenerId = listener.Avatar.Id }));
            // LIBFOPSLOP_PEER_HEAR_TALK=1: also talk (noise frames) for 30 s, so the GUI session's echo canceller has an
            // active far end while its own talk is checked (double talk without acoustic echo must leave the talker intact).
            using var talkStop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var talking = Environment.GetEnvironmentVariable("LIBFOPSLOP_PEER_HEAR_TALK") == "1"
                ? Task.Run(async () =>
                {
                    var noise = new byte[80];
                    noise[0] = 0xF8;
                    var pace = System.Diagnostics.Stopwatch.StartNew();
                    for (var frame = 0; frame < 1500 && !talkStop.IsCancellationRequested; frame++)
                    {
                        while (pace.Elapsed.TotalMilliseconds < frame * 20.0)
                        {
                            await Task.Delay(1, talkStop.Token);
                        }

                        Random.Shared.NextBytes(noise.AsSpan(1));
                        listen.SendAudio(noise, 960, frame == 0);
                    }
                }, talkStop.Token)
                : Task.CompletedTask;
            var position = System.Diagnostics.Stopwatch.StartNew();
            while (position.Elapsed.TotalSeconds < 40)
            {
                if (listener.Avatar.Location is { } location && (int)position.Elapsed.TotalSeconds % 5 == 0)
                {
                    listen.SendData(PositionJson(location));
                }

                await Task.Delay(1000, token);
            }

            talkStop.Cancel();
            try
            {
                await talking;
            }
            catch (OperationCanceledException)
            {
            }

            clockDevice.StopPlayback();
            var stats = playback.Stats;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "gui-peer-voice-hear",
                code = "Heard",
                rtpReceived = listen.RtpReceived,
                rtpSent = listen.RtpSent,
                stats.PacketsReceived,
                stats.Lost,
                stats.Concealed,
                audibleSeconds = recorder.AudibleFrames / 48000.0,
                maxRms = Math.Round(recorder.MaxRms, 4),
                pitches = recorder.DominantPitches(),
                speakingMessages = speaking.Count,
                firstSpeaking = speaking.Take(3),
            }));
            await listener.Voice.BreakAsync(listenSession, token);
            listen.Dispose();
        }

        /// <summary>
        /// gui-peer-voice-call (V12): a p2p call between the peer and the GUI session through the library's call mode.
        /// LIBFOPSLOP_PEER_CALL=answer (default) waits up to 120 s for the GUI session's call invitation, joins it (the
        /// invitation's channel, else ChatSessionRequest "call"); =call rings <c>--target</c> (StartP2PVoice + "call" +
        /// JoinCall waiting for the peer). Once connected the peer talks a 440 Hz tone for 8 s, listens 25 s more reporting
        /// the pitch it hears, then hangs up (or reports when the other side hung up first).
        /// </summary>
        public static async Task RunPeerCallAsync(SecondLifeClient peer, Guid? target, CancellationToken token)
        {
            var mode = Environment.GetEnvironmentVariable("LIBFOPSLOP_PEER_CALL") ?? "answer";
            await using var session = new VoiceSession(peer);
            var recorder = new RecordingSource(session.Playback, true);
            using var clockDevice = new NullVoiceAudioDevice();
            clockDevice.StartPlayback(recorder);
            session.Start();
            if (mode == "call")
            {
                var callee = target ?? throw new LiveCheckException("PeerCallNeedsTarget");
                var sessionId = await peer.Chat.StartP2PVoiceAsync(callee, "webrtc", token);
                var channel = await peer.Chat.RequestVoiceCallAsync(sessionId, token);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice-call", code = "Calling", sessionId, channel.ChannelUri }));
                session.JoinCall(channel, waitForPeer: true, hangUpWhenAlone: true);
            }
            else
            {
                using var invitations = peer.Subscribe<VoiceCallInvitationEvent>();
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                wait.CancelAfter(TimeSpan.FromSeconds(120));
                var invitation = await invitations.ReadAsync(wait.Token);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "gui-peer-voice-call",
                    code = "Invited",
                    invitation.SessionId,
                    invitation.CallerId,
                    invitation.CallerName,
                    invitation.P2P,
                    channelInInvite = invitation.Channel is not null,
                }));
                var channel = invitation.Channel ?? await peer.Chat.RequestVoiceCallAsync(invitation.SessionId, token);
                if (!invitation.P2P)
                {
                    await peer.Chat.AcceptVoiceInvitationAsync(invitation.SessionId, token);
                }

                session.JoinCall(channel, waitForPeer: false, hangUpWhenAlone: invitation.P2P);
            }

            if (!await WaitAsync(() => session.CallState is VoiceCallState.Connected or VoiceCallState.Ended, 60, token)
                || session.CallState != VoiceCallState.Connected)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice-call", code = "NotConnected", state = session.CallState.ToString(), session.CallEndReason, session.LastError }));
                return;
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "gui-peer-voice-call", code = "Connected", channel = session.ChannelKind, participants = session.Participants.Count }));
            var feed = new VoiceTestFeed(8, 440, 0.4);
            session.Microphone.Muted = false;
            feed.Start(samples => session.Microphone.Push(samples));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 33 && session.CallState == VoiceCallState.Connected)
            {
                await Task.Delay(250, token);
            }

            feed.Stop();
            var endedByOther = session.CallState == VoiceCallState.Ended;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "gui-peer-voice-call",
                code = endedByOther ? "OtherHungUp" : "HangingUp",
                state = session.CallState.ToString(),
                session.CallEndReason,
                micPacketsSent = session.MicrophonePacketsSent,
                session.Playback.Stats.PacketsReceived,
                audibleSeconds = recorder.AudibleFrames / 48000.0,
                pitches = recorder.DominantPitches(),
            }));
            session.LeaveCall();
            await Task.Delay(1500, token);
            clockDevice.StopPlayback();
        }

        private static async Task<bool> WaitAsync(Func<bool> condition, int seconds, CancellationToken token)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }

                await Task.Delay(50, token);
            }

            return true;
        }

        /// <summary>Pulls a playback like an audio device would, measuring level and optionally keeping the PCM.</summary>
        private sealed class RecordingSource(IVoiceAudioSource playback, bool keep) : IVoiceAudioSource
        {
            private readonly List<float> _samples = [];

            public long Frames { get; private set; }
            public long AudibleFrames { get; private set; }
            public double MaxRms { get; private set; }

            public void Read(Span<float> stereo)
            {
                playback.Read(stereo);
                var sum = 0.0;
                foreach (var sample in stereo)
                {
                    sum += sample * sample;
                }

                var rms = Math.Sqrt(sum / Math.Max(1, stereo.Length));
                MaxRms = Math.Max(MaxRms, rms);
                Frames += stereo.Length / 2;
                if (rms > 0.001)
                {
                    AudibleFrames += stereo.Length / 2;
                }

                if (keep)
                {
                    foreach (var sample in stereo)
                    {
                        _samples.Add(sample);
                    }
                }
            }

            /// <summary>
            /// Goertzel power ratios over the audible span (left channel): low/high tone in its first third and high/low in
            /// its last third.
            /// </summary>
            public (double First, double Last) ToneRatios(double lowHz, double highHz)
            {
                var frames = _samples.Count / 2;
                int first = -1, last = -1;
                for (var i = 0; i < frames; i++)
                {
                    if (Math.Abs(_samples[2 * i]) > 0.01)
                    {
                        first = first < 0 ? i : first;
                        last = i;
                    }
                }

                if (first < 0 || last - first < 48000)
                {
                    return (0, 0);
                }

                var third = (last - first) / 3;
                var lowFirst = Goertzel(first, third, lowHz);
                var highFirst = Goertzel(first, third, highHz);
                var lowLast = Goertzel(last - third, third, lowHz);
                var highLast = Goertzel(last - third, third, highHz);
                return (lowFirst / Math.Max(highFirst, 1e-12), highLast / Math.Max(lowLast, 1e-12));
            }

            /// <summary>Per audible second (left channel RMS above 0.01): the strongest 10 Hz step between 100 and 2000 Hz, as "second:Hz".</summary>
            public List<string> DominantPitches()
            {
                var result = new List<string>();
                var frames = _samples.Count / 2;
                for (var start = 0; start + 48000 <= frames; start += 48000)
                {
                    var sum = 0.0;
                    for (var i = start; i < start + 48000; i++)
                    {
                        sum += _samples[2 * i] * _samples[2 * i];
                    }

                    if (Math.Sqrt(sum / 48000) < 0.01)
                    {
                        continue;
                    }

                    double best = 0, bestHz = 0;
                    for (var hz = 100; hz <= 2000; hz += 10)
                    {
                        var power = Goertzel(start, 48000, hz);
                        if (power > best)
                        {
                            best = power;
                            bestHz = hz;
                        }
                    }

                    result.Add($"{start / 48000}:{bestHz}");
                }

                return result;
            }

            private double Goertzel(int start, int count, double hz)
            {
                var coefficient = 2 * Math.Cos(2 * Math.PI * hz / 48000);
                double s1 = 0, s2 = 0;
                for (var i = start; i < start + count; i++)
                {
                    var s0 = _samples[2 * i] + (coefficient * s1) - s2;
                    s2 = s1;
                    s1 = s0;
                }

                return (s1 * s1) + (s2 * s2) - (coefficient * s1 * s2);
            }

            public void WriteWav(string path)
            {
                using var writer = new BinaryWriter(File.Create(path));
                var dataBytes = _samples.Count * 2;
                writer.Write("RIFF"u8);
                writer.Write(36 + dataBytes);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)2);
                writer.Write(48000);
                writer.Write(48000 * 4);
                writer.Write((short)4);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(dataBytes);
                foreach (var sample in _samples)
                {
                    writer.Write((short)Math.Clamp(sample * 32768f, -32768f, 32767f));
                }
            }
        }
    }
}

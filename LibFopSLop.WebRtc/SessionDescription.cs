using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LibFopSLop.WebRtc
{
    /// <summary>One ICE candidate as carried in SDP (<c>a=candidate:</c>) or trickled through VoiceSignalingRequest.</summary>
    public sealed record IceCandidate(
        string Foundation,
        int Component,
        string Protocol,
        uint Priority,
        string Address,
        int Port,
        string Type)
    {
        /// <summary>The attribute value without the <c>a=</c> prefix: "candidate:1 1 udp 2122260223 10.0.0.2 60000 typ host".</summary>
        public override string ToString()
        {
            return string.Create(CultureInfo.InvariantCulture, $"candidate:{Foundation} {Component} {Protocol} {Priority} {Address} {Port} typ {Type}");
        }

        /// <summary>Parses "candidate:..." or "a=candidate:..." (extra extension fields are ignored).</summary>
        public static IceCandidate? Parse(string text)
        {
            var value = text.Trim();
            if (value.StartsWith("a=", StringComparison.Ordinal))
            {
                value = value[2..];
            }

            if (value.StartsWith("candidate:", StringComparison.Ordinal) == false)
            {
                return null;
            }

            var parts = value["candidate:".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 8
                || parts[6] != "typ"
                || int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var component) == false
                || uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) == false
                || int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) == false)
            {
                return null;
            }

            return new IceCandidate(parts[0], component, parts[2].ToLowerInvariant(), priority, parts[4], port, parts[7]);
        }

        /// <summary>RFC 8445 5.1.2.1 priority: (2^24)type + (2^8)local + (256 - component).</summary>
        public static uint ComputePriority(int typePreference, int localPreference, int component)
        {
            return (uint)((typePreference << 24) + (localPreference << 8) + (256 - component));
        }
    }

    /// <summary>
    /// The SDP the voice client offers and the parts of the server's answer it needs. The offer matches what
    /// libwebrtc produces for one Opus audio transceiver plus the "SLData" data channel, bundled on one transport,
    /// after the official viewer's munging of the Opus line to 48 kHz stereo (llwebrtc.cpp:2044-2068).
    /// </summary>
    public sealed class SessionDescription
    {
        public const int OpusPayloadType = 111;

        public string IceUfrag { get; init; } = string.Empty;
        public string IcePassword { get; init; } = string.Empty;
        public string Fingerprint { get; init; } = string.Empty;
        public string FingerprintAlgorithm { get; init; } = "sha-256";

        /// <summary>actpass (offer), active or passive (answer). An answer of passive makes us the DTLS client.</summary>
        public string Setup { get; init; } = "actpass";

        public int OpusPayload { get; init; } = OpusPayloadType;
        public int SctpPort { get; init; } = 5000;
        public int MaxMessageSize { get; init; } = 262144;
        public bool IceLite { get; init; }
        public IReadOnlyList<string> Mids { get; init; } = ["0", "1"];
        public IReadOnlyList<IceCandidate> Candidates { get; init; } = [];
        public uint? RemoteAudioSsrc { get; init; }

        /// <summary>Random ICE credentials: a 4-character ufrag and 24-character password (RFC 8839 5.4 minimums).</summary>
        public static (string Ufrag, string Password) CreateIceCredentials()
        {
            return (RandomToken(4), RandomToken(24));
        }

        private static string RandomToken(int length)
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
            Span<byte> bytes = stackalloc byte[length];
            RandomNumberGenerator.Fill(bytes);
            var chars = new char[length];
            for (var index = 0; index < length; index++)
            {
                chars[index] = alphabet[bytes[index] & 63];
            }

            return new string(chars);
        }

        /// <summary>A random RTCP canonical name (the offer's a=ssrc cname and the SDES item of our RTCP).</summary>
        public static string CreateCname() => RandomToken(16);

        /// <summary>Writes the offer: BUNDLE of an Opus sendrecv audio section (mid 0) and the data channel (mid 1).</summary>
        public static string WriteOffer(string iceUfrag, string icePassword, string fingerprint, uint audioSsrc, IReadOnlyList<IceCandidate>? candidates = null, string? cname = null)
        {
            var sessionId = RandomNumberGenerator.GetInt32(1, int.MaxValue);
            cname ??= CreateCname();
            var builder = new StringBuilder();
            void Line(string text) => builder.Append(text).Append("\r\n");
            Line("v=0");
            Line(string.Create(CultureInfo.InvariantCulture, $"o=- {sessionId} 2 IN IP4 127.0.0.1"));
            Line("s=-");
            Line("t=0 0");
            Line("a=group:BUNDLE 0 1");
            Line("a=msid-semantic: WMS");
            void Transport()
            {
                Line("c=IN IP4 0.0.0.0");
                Line("a=ice-ufrag:" + iceUfrag);
                Line("a=ice-pwd:" + icePassword);
                Line("a=ice-options:trickle");
                Line("a=fingerprint:sha-256 " + fingerprint);
                Line("a=setup:actpass");
                if (candidates is not null)
                {
                    foreach (var candidate in candidates)
                    {
                        Line("a=" + candidate);
                    }
                }
            }

            Line(string.Create(CultureInfo.InvariantCulture, $"m=audio 9 UDP/TLS/RTP/SAVPF {OpusPayloadType}"));
            Transport();
            Line("a=rtcp:9 IN IP4 0.0.0.0");
            Line("a=mid:0");
            Line("a=sendrecv");
            Line("a=msid:- audio0");
            Line("a=rtcp-mux");
            Line(string.Create(CultureInfo.InvariantCulture, $"a=rtpmap:{OpusPayloadType} opus/48000/2"));
            Line(string.Create(CultureInfo.InvariantCulture,
                $"a=fmtp:{OpusPayloadType} minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1;maxplaybackrate=48000;sprop-maxplaybackrate=48000;sprop-maxcapturerate=48000"));
            Line(string.Create(CultureInfo.InvariantCulture, $"a=ssrc:{audioSsrc} cname:{cname}"));
            Line("m=application 9 UDP/DTLS/SCTP webrtc-datachannel");
            Transport();
            Line("a=mid:1");
            Line("a=sctp-port:5000");
            Line("a=max-message-size:262144");
            return builder.ToString();
        }

        /// <summary>
        /// Parses an answer. Session-level and first-section transport attributes are used (both sections share one
        /// BUNDLE transport); candidates from every section are collected.
        /// </summary>
        public static SessionDescription Parse(string sdp)
        {
            string ufrag = string.Empty, password = string.Empty, fingerprint = string.Empty, algorithm = "sha-256", setup = "actpass";
            var opus = OpusPayloadType;
            var sctpPort = 5000;
            var maxMessage = 65536;
            var iceLite = false;
            uint? ssrc = null;
            var mids = new List<string>();
            var candidates = new List<IceCandidate>();
            var section = -1;
            foreach (var raw in sdp.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("m=", StringComparison.Ordinal))
                {
                    section++;
                    continue;
                }

                if (line.StartsWith("a=", StringComparison.Ordinal) == false)
                {
                    continue;
                }

                var attribute = line[2..];
                var colon = attribute.IndexOf(':');
                var name = colon < 0 ? attribute : attribute[..colon];
                var value = colon < 0 ? string.Empty : attribute[(colon + 1)..];
                switch (name)
                {
                    case "ice-ufrag" when ufrag.Length == 0:
                        ufrag = value.Trim();
                        break;
                    case "ice-pwd" when password.Length == 0:
                        password = value.Trim();
                        break;
                    case "ice-lite":
                        iceLite = true;
                        break;
                    case "fingerprint" when fingerprint.Length == 0:
                        var space = value.IndexOf(' ');
                        if (space > 0)
                        {
                            algorithm = value[..space].Trim().ToLowerInvariant();
                            fingerprint = value[(space + 1)..].Trim();
                        }

                        break;
                    case "setup" when section <= 0:
                        setup = value.Trim();
                        break;
                    case "mid":
                        mids.Add(value.Trim());
                        break;
                    case "candidate":
                        if (IceCandidate.Parse(attribute) is { } candidate)
                        {
                            candidates.Add(candidate);
                        }

                        break;
                    case "rtpmap":
                        var parts = value.Split(' ', 2);
                        if (parts.Length == 2
                            && parts[1].StartsWith("opus/", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var payload))
                        {
                            opus = payload;
                        }

                        break;
                    case "sctp-port":
                        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out sctpPort);
                        break;
                    case "max-message-size":
                        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxMessage);
                        break;
                    case "ssrc" when section == 0 && ssrc is null:
                        var ssrcText = value.Split(' ', 2)[0];
                        if (uint.TryParse(ssrcText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSsrc))
                        {
                            ssrc = parsedSsrc;
                        }

                        break;
                }
            }

            return new SessionDescription
            {
                IceUfrag = ufrag,
                IcePassword = password,
                Fingerprint = fingerprint,
                FingerprintAlgorithm = algorithm,
                Setup = setup,
                OpusPayload = opus,
                SctpPort = sctpPort,
                MaxMessageSize = maxMessage,
                IceLite = iceLite,
                Mids = mids,
                Candidates = candidates,
                RemoteAudioSsrc = ssrc,
            };
        }
    }
}

using System.Buffers.Binary;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed class LlsdBinaryTests
    {
        private static byte[] EncodeMap(params (string Key, byte[] Value)[] entries)
        {
            var buffer = new List<byte>();
            buffer.Add((byte)'{');
            buffer.AddRange(BigEndian((uint)entries.Length));
            foreach (var (key, value) in entries)
            {
                buffer.Add((byte)'k');
                buffer.AddRange(String(key));
                buffer.AddRange(value);
            }

            buffer.Add((byte)'}');
            return buffer.ToArray();
        }

        private static byte[] String(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return [.. BigEndian((uint)bytes.Length), .. bytes];
        }

        private static byte[] Binary(byte[] bytes)
        {
            return [(byte)'b', .. BigEndian((uint)bytes.Length), .. bytes];
        }

        private static byte[] BigEndian(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        [Fact]
        public void ASharedReadHandsOutBinariesAsSlicesOfThePayload()
        {
            var payload = EncodeMap(("first", Binary([1, 2, 3])), ("second", EncodeMap(("inner", Binary([9, 8])))));

            var copied = Assert.IsType<LlsdXml.Map>(LlsdBinary.Read(payload));
            var shared = Assert.IsType<LlsdXml.Map>(LlsdBinary.ReadShared(payload));
            var first = Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(shared.Entries["first"]).Data;
            var inner = Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(
                Assert.IsType<LlsdXml.Map>(shared.Entries["second"]).Entries["inner"]).Data;
            Assert.Equal(new byte[] { 1, 2, 3 }, first.ToArray());
            Assert.Equal(new byte[] { 9, 8 }, inner.ToArray());

            // The shared read looks at the payload itself; the ordinary read took its own copy.
            Array.Fill(payload, (byte)0x55);
            Assert.Equal(new byte[] { 0x55, 0x55, 0x55 }, first.ToArray());
            Assert.Equal(new byte[] { 0x55, 0x55 }, inner.ToArray());
            Assert.Equal(
                new byte[] { 1, 2, 3 },
                Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(copied.Entries["first"]).Data.ToArray());
        }

        [Fact]
        public void KeysThatShareASlotStayApartAndABrokenKeyIsStillRefused()
        {
            // Far more names than slots, so most push another one out
            var names = Enumerable.Range(0, 2_000).Select(index => $"name{index}").Append(new string('k', 40)).Append("Gr\u00f6\u00dfe").ToArray();
            for (var turn = 0; turn < 2; turn++)
            {
                foreach (var name in names)
                {
                    var map = Assert.IsType<LlsdXml.Map>(LlsdBinary.Read(EncodeMap((name, [(byte)'1']))));
                    Assert.Equal(name, Assert.Single(map.Entries).Key);
                }
            }

            var broken = EncodeMap(("ab", [(byte)'1']));
            var at = broken.AsSpan().IndexOf("ab"u8);
            broken[at] = 0xFF;
            Assert.Throws<DecoderFallbackException>(() => LlsdBinary.Read(broken));
        }

        [Fact]
        public void ASharedReadRejectsTrailingBytesLikeTheOrdinaryOne()
        {
            byte[] payload = [.. EncodeMap(("a", Binary([1]))), 0];

            Assert.ThrowsAny<Exception>(() => LlsdBinary.ReadShared(payload));
        }

        [Fact]
        public void BinaryLlsdParsesMapsBinaryStringsAndScalars()
        {
            var payload = EncodeMap(("files", EncodeMap(("builtins.txt", Binary("hi"u8.ToArray())))),
                ("count", [(byte)'i', .. BigEndian(7)]),
                ("real", [(byte)'r', 0x40, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]),
                ("flag", [(byte)'1']),
                ("text", [(byte)'s', .. String("value")]));

            Assert.True(LlsdBinary.IsBinary(payload));
            var map = Assert.IsType<LlsdXml.Map>(LlsdBinary.Read(payload));
            var files = Assert.IsType<LlsdXml.Map>(map.Entries["files"]);
            Assert.Equal("hi"u8.ToArray(), Assert.IsType<LlsdXml.Scalar<ReadOnlyMemory<byte>>>(files.Entries["builtins.txt"]).Data.ToArray());
            Assert.Equal(7, Assert.IsType<LlsdXml.Scalar<int>>(map.Entries["count"]).Data);
            Assert.Equal(2.0, Assert.IsType<LlsdXml.Scalar<double>>(map.Entries["real"]).Data);
            Assert.True(Assert.IsType<LlsdXml.Scalar<bool>>(map.Entries["flag"]).Data);
            Assert.Equal("value", Assert.IsType<LlsdXml.Scalar<string>>(map.Entries["text"]).Data);
        }

        [Fact]
        public void BinaryLlsdSkipsTheLowercaseHeaderAndRejectsTruncatedPayloads()
        {
            var body = EncodeMap(("files", EncodeMap(("a.txt", Binary("x"u8.ToArray())))));
            var withHeader = "<?llsd/binary?>"u8.ToArray().Concat(new[] { (byte)'\n' }).Concat(body).ToArray();
            Assert.True(LlsdBinary.IsBinary(withHeader));
            Assert.IsType<LlsdXml.Map>(LlsdBinary.Read(withHeader));

            Assert.False(LlsdBinary.IsBinary("<llsd><map /></llsd>"u8.ToArray()));
            Assert.Throws<LlsdBinary.ParseException>(() => LlsdBinary.Read(body[..^1]));
        }

        [Fact]
        public async Task ScriptDefinitionsReadsGzippedBinaryLlsd()
        {
            var token = TestContext.Current.CancellationToken;
            var body = EncodeMap(("files", EncodeMap(("builtins.txt", Binary("keywords"u8.ToArray())))));
            var withHeader = "<?llsd/binary?>"u8.ToArray().Concat(new[] { (byte)'\n' }).Concat(body).ToArray();
            using var compressed = new MemoryStream();
            using (var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(withHeader);
            }

            var payload = compressed.ToArray();
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["ScriptDefinitions"] = new("https://example.invalid/defs") });
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.ByteArrayContent(payload) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-gzip") } },
            })));

            var files = await http.GetScriptDefinitionsAsync(grants, token);
            Assert.Equal("keywords"u8.ToArray(), Assert.Single(files).Value);
        }

        [Fact]
        public async Task ScriptDefinitionsAcceptsXmlTextAndTreatsAMissingFilesMapAsNoUpdate()
        {
            var token = TestContext.Current.CancellationToken;
            var grants = new RegionCapabilities(new Dictionary<string, Uri> { ["ScriptDefinitions"] = new("https://example.invalid/defs") });
            var textMode = true;
            using var http = new GridHttp(new StubHttpHandler((_, _) => Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(textMode
                    ? "<llsd><map><key>files</key><map><key>lsl_keywords.xml</key><string>keyword text</string></map></map></llsd>"
                    : "<llsd><map><key>other</key><integer>1</integer></map></llsd>", System.Text.Encoding.UTF8, "application/xml"),
            })));

            var files = await http.GetScriptDefinitionsAsync(grants, token);
            Assert.Equal("keyword text"u8.ToArray(), Assert.Single(files).Value);

            // A document without the files map is a warning in the viewer, not a failed fetch.
            textMode = false;
            Assert.Empty(await http.GetScriptDefinitionsAsync(grants, token));
        }
    }
}

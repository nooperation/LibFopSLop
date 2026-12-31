using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Serves one logical GL program (the world uber shader) with compile-time specialised variants.
    /// Under ANGLE/D3D11 uniform branches around implicit-derivative samples are flattened, so the uber
    /// fragment shader pays for every path (terrain, water, mirror, probes, eight lights, projectors) on every
    /// pixel; turning the deciding uniforms into constants removed most of that cost (renderer-todo A1).
    /// <para>
    /// A variant replaces some <c>uniform</c> declarations with <c>const</c> values. Every variant binds each
    /// uniform to the uber program's location (GL_CHROMIUM_bind_uniform_location, or numbers in the source on GLES 3.1), so the renderer keeps one
    /// set of cached locations. Uniform values are mirrored here and replayed when the bound variant changes,
    /// so the renderer's own redundant-set caches stay valid: logically there is still one program. The variant
    /// for a draw is chosen from the mirrored values of the key uniforms, which is exactly equivalent to the
    /// whole program. Variants link in the background (KHR_parallel_shader_compile).
    /// </para>
    /// <para>
    /// The whole program takes the D3D compiler 10-40 s, so the one a session starts with is a stand-in that holds
    /// the lite shading alone (<see cref="CreateStandInFragment"/>) and compiles in about a second. A draw whose variant is not ready
    /// takes one that draws the same picture, then the whole program if there is one, then the stand-in; the whole
    /// one is compiled last, and never while everything is drawn in lite shading. The locations are numbered here
    /// (<see cref="AssignLocations"/>), as the stand-in has no use for most uniforms and could not tell them.
    /// </para>
    /// </summary>
    internal sealed class GlProgramVariantGroup
    {
        private const uint CompletionStatusKhr = 0x91B1;
        private const int MaximumVariants = 128;

        /// <summary>Programs the graphics layer may compile at the same time.</summary>
        internal static int MostCompiles { get; set; } = SelectMostCompiles(Environment.ProcessorCount, Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADER_COMPILES"));

        internal static int SelectMostCompiles(int processors, string? overrideValue)
        {
            return int.TryParse(overrideValue, out var chosen) && chosen > 0 ? chosen : Math.Clamp(processors / 2, 1, 4);
        }
        private const int Matrix = 16;
        private const int WholeMissingFrames = 60;

        private static readonly Regex s_uniformDeclaration = new(
            @"uniform\s+(?:(?:lowp|mediump|highp)\s+)?(?<type>\w+)\s+(?<name>\w+)\s*;",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly OpenGlApi _api;
        private readonly string _vertexSource;
        private readonly string _fragmentSource;
        private readonly bool _alphaOnlyMerge;
        private readonly bool _parallelCompile;
        private readonly bool _numbersInSource;
        private GlProgramBuilder? _builder;
        private readonly (string Name, int Location)[] _bindings;
        private readonly Dictionary<string, int> _locations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
        private readonly string _bindingTag;

        // Mirrored uniform state of the logical program, by location.
        private readonly byte[] _kinds;
        private readonly float[] _values;
        private readonly long[] _versions;
        private long _version;

        private readonly KeyUniform[] _keyUniforms;
        private readonly int _renderModeLocation;
        private readonly int _mergeLayerModeLocation;
        private readonly int _lightCountLocation;
        private readonly int _spotCountLocation;
        private readonly int _probeCountLocation;
        private readonly int _environmentCountLocation;
        private readonly int _maskPassLocation;
        private readonly int _materialFlagsLocation;
        private readonly int _liteShadingLocation;
        private readonly Variant _standIn;
        private Variant? _whole;
        private bool _wholeMissing;
        private int _wholeMissingFrames;
        private int _readyVersion;
        private readonly Dictionary<int, Variant> _variants = [];
        private readonly List<Variant> _pending = [];
        private Variant _current;
        // Program last bound through this group; uint.MaxValue forces the next bind to reach the driver.
        private uint _glProgram = uint.MaxValue;

        /// <summary>A location of its own for every uniform of the two sources, from 0.</summary>
        public static (string Name, int Location)[] AssignLocations(string vertexSource, string fragmentSource)
        {
            return s_uniformDeclaration.Matches(vertexSource)
                .Concat(s_uniformDeclaration.Matches(fragmentSource))
                .Select(static match => match.Groups["name"].Value)
                .Distinct(StringComparer.Ordinal)
                .Select(static (name, index) => (name, index))
                .ToArray();
        }

        /// <summary>
        /// A GLSL ES 3.00 source as 3.10 with every uniform's location written into its declaration, for drivers without
        /// GL_CHROMIUM_bind_uniform_location (phones).
        /// </summary>
        public static string NumberUniforms(string source, (string Name, int Location)[] bindings)
        {
            var locations = bindings.ToDictionary(static binding => binding.Name, static binding => binding.Location, StringComparer.Ordinal);
            return s_uniformDeclaration
                .Replace(source, match => $"layout(location = {locations[match.Groups["name"].Value]}) {match.Value}")
                .Replace("#version 300 es", "#version 310 es", StringComparison.Ordinal);
        }

        /// <summary>
        /// The world shader with nothing but lite shading, for every kind of surface: water comes out as a plain tinted one,
        /// and there are no bumps and no debug views.
        /// </summary>
        public static string CreateStandInFragment(string fragmentSource)
        {
            var constants = new Dictionary<string, string>(StringComparer.Ordinal) { ["uLiteShading"] = "1", ["uLegacyBump"] = "0" };
            foreach (var name in KeySpecs.First(static spec => spec.Bit == DebugZeroBit).Names)
            {
                constants[name] = "0";
            }

            var source = ReplaceUniforms(fragmentSource, constants)
                .Replace(LiteShadingTest, "if (true)", StringComparison.Ordinal)
                .Replace("uMaterialFlags.y", "0.0", StringComparison.Ordinal);
            return AfterVersion(source, "#define WORLD_LIGHT_SLOTS 4\n#define WORLD_SPOT_SLOTS 1\n");
        }

        // Directives must follow #version
        private static string AfterVersion(string source, string text)
        {
            var newline = source.IndexOf('\n');
            return newline < 0 ? source + "\n" + text : source.Insert(newline + 1, text);
        }

        /// <param name="logicalProgram">The linked stand-in, with its uniforms at <paramref name="bindings"/>.</param>
        public GlProgramVariantGroup(
            OpenGlApi api, uint logicalProgram, string vertexSource, string fragmentSource, (string Name, int Location)[] bindings, bool parallelCompile,
            bool numbersInSource = false, GlProgramBuilder? builder = null)
        {
            _api = api;
            Logical = logicalProgram;
            _vertexSource = vertexSource;
            _fragmentSource = fragmentSource;
            _alphaOnlyMerge = fragmentSource.Contains(SuppressionPassTest, StringComparison.Ordinal);
            _parallelCompile = parallelCompile;
            _numbersInSource = numbersInSource;
            _builder = builder;

            foreach (var match in s_uniformDeclaration.Matches(vertexSource).Concat(s_uniformDeclaration.Matches(fragmentSource)))
            {
                _types.TryAdd(match.Groups["name"].Value, match.Groups["type"].Value);
            }

            _bindings = bindings;
            foreach (var (name, location) in bindings)
            {
                _locations.Add(name, location);
            }

            LocationCount = bindings.Length;
            _kinds = new byte[LocationCount];
            _values = new float[LocationCount * Matrix];
            _versions = new long[LocationCount];
            var tag = new StringBuilder();
            foreach (var (name, location) in _bindings)
            {
                tag.Append(name).Append('=').Append(location).Append(';');
            }

            if (GlProgramBinaryCache.Enabled == false)
            {
                // Drivers keep programs by their source as well
                tag.Append(Guid.NewGuid());
            }

            _bindingTag = "// variant-bindings " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(tag.ToString())))[..16];

            _renderModeLocation = LocationOf("uRenderMode");
            _mergeLayerModeLocation = LocationOf("uMergeLayerMode");
            _lightCountLocation = LocationOf("uLightCount");
            _spotCountLocation = LocationOf("uSpotCount");
            _probeCountLocation = LocationOf("uProbeCount");
            _environmentCountLocation = LocationOf("uEnvironmentMapCount");
            _maskPassLocation = LocationOf("uWaterExclusionMaskPass");
            _materialFlagsLocation = _types.TryGetValue("uMaterialFlags", out var flagsType) && flagsType == "vec4"
                ? LocationOf("uMaterialFlags")
                : -1;
            _liteShadingLocation = _types.TryGetValue("uLiteShading", out var liteType) && liteType == "int"
                ? LocationOf("uLiteShading")
                : -1;
            var keys = new List<KeyUniform>();
            foreach (var spec in KeySpecs)
            {
                var locations = spec.Names
                    .Select(name => (Name: name, Location: LocationOf(name)))
                    .Where(entry => entry.Location >= 0 && _types.ContainsKey(entry.Name))
                    .ToArray();
                if (locations.Length > 0)
                {
                    keys.Add(new KeyUniform(
                        spec.Bit,
                        locations.Select(entry => entry.Location).ToArray(),
                        locations.Select(entry => _types[entry.Name] == "float").ToArray(),
                        locations.Select(entry => entry.Name).ToArray()));
                }
            }

            _keyUniforms = [.. keys];
            _standIn = new Variant(-1, logicalProgram).Initialize(LocationCount);
            _standIn.Ready = true;
            _standIn.Active = ActiveFor(logicalProgram) ?? throw new NotSupportedException("The uniform locations were not taken.");
            _current = _standIn;
            Enabled = _renderModeLocation >= 0;
        }

        private const int LightsZeroBit = 0;
        private const int SpotsZeroBit = 1;
        private const int MirrorZeroBit = 2;
        private const int ProbesZeroBit = 3;
        private const int SsrZeroBit = 4;
        private const int DebugZeroBit = 5;
        private const int IrradiancePassZeroBit = 7;
        private const int PointShadowZeroBit = 12;
        private const int TerrainPbrBit = 8;
        private const int WaterReflectionBit = 9;
        private const int WaterRefractionBit = 10;

        /// <summary>Key bits: a set bit means "every listed uniform is zero", compiled as a constant zero.</summary>
        private static readonly (int Bit, string[] Names)[] KeySpecs =
        [
            (0, ["uLightCount"]),
            (1, ["uSpotCount"]),
            (2, ["uMirrorEnabled"]),
            (3, ["uProbeCount"]),
            (4, ["uSsrEnabled"]),
            (5, ["uDebugView", "uShadowDebug", "uTerrainDebug", "uWaterDepthDebug", "uWaterExclusionDebug", "uDebugTintPbr"]),
            (7, ["uIrradiancePass"]),
            (8, ["uTerrainPbr"]),
            (9, ["uWaterReflectionEnabled"]),
            (10, ["uWaterRefractionEnabled"]),
            (11, ["uWaterFogEnabled"]),
            (12, ["uPointShadowEnabled"]),
            // Material map flags (render mode 0 only: terrain and water reuse these units for other inputs).
            // A face without the map then compiles without the sampler, and ANGLE re-applies fewer samplers on
            // every texture change.
            (OcclusionZeroBit, ["uOcclusionTextureEnabled"]),
            (EmissiveZeroBit, ["uEmissiveTextureEnabled"]),
            // Unskinned draws (static world, prims) compile the vertex stage without the palette sampler.
            (SkinZeroBit, ["uSkinEnabled"]),
            // Render mode 0 only: every map reads texture coordinate set 0 and the draw is not an instanced
            // particle batch, so the vertex stage neither reads nor hands on sets 1-3 (SpecializeVertex).
            (PlainCoordinatesBit, ["uTextureCoordinateSet", "uNormalTextureCoordinateSet", "uPbrTextureCoordinateSet", "uEmissiveTextureCoordinateSet", "uOcclusionTextureCoordinateSet", "uParticleInstancing"]),
        ];

        private const int OcclusionZeroBit = 6;
        private const int EmissiveZeroBit = 21;
        // uMaterialFlags.y (normal map bound) and .z (specular/metallic-roughness map bound) are vector components,
        // so these bits replace the component reads with 0.0 in render mode 0.
        private const int NoNormalMapBit = 22;
        private const int NoSpecularMapBit = 23;
        private const int SkinZeroBit = 24;

        // Set when uMaterialFlags.x selects a texture array layer (>= 2). Not a zero bit: the array and 2D variants each
        // keep exactly one base sampler, so a variant only serves draws with the same setting.
        internal const int BaseArrayBit = 25;
        internal const string BaseArrayTest = "uMaterialFlags.x > 1.5";

        // Bits whose set state means "compiled as zero": a variant may only serve draws that have them set too.
        private const int ZeroBitsMask = ((1 << LightSlotShift) - 1)
            | (1 << EmissiveZeroBit) | (1 << NoNormalMapBit) | (1 << NoSpecularMapBit) | (1 << SkinZeroBit)
            | (1 << PlainCoordinatesBit);

        // Slot buckets above the zero flags: bits 13-14 light slots (0 = 8, 1 = 2, 2 = 4), bit 15 one
        // projector slot, bits 16-17 probe slots (0 = 4, 1 = 1, 2 = 2), bit 18 one environment cube. Render
        // mode sits at bit 24.
        private const int LightSlotShift = 13;
        private const int SingleSpotBit = 15;
        private const int ProbeSlotShift = 16;
        private const int SingleEnvironmentBit = 18;
        private const int MaskPassShift = 19;
        private const int AlphaOnlyMaskPass = 2;
        internal const string LiteShadingTest = "if (uLiteShading != 0 && uRenderMode != 2 && uDebugView == 0 && uShadowDebug < 0.5 && uDebugTintPbr < 0.5)";
        internal const string SuppressionPassTest = "if (uWaterExclusionMaskPass > 2.5)";
        // Bits 26-27: uLiteShading (0 official shading, 1 lite, 2 lite cost bound), compiled as that constant so
        // a lite variant holds the lite path alone. Not a zero bit: a variant serves only its own level.
        internal const int LiteShadingShift = 26;
        // Bit 28: only texture coordinate set 0 is read and the draw is not instanced particles (a zero bit, see
        // KeySpecs). Terrain keeps its band coordinates in set 1, so the bit exists in render mode 0 alone.
        internal const int PlainCoordinatesBit = 28;
        // Render modes 0-2 (ComputeKey refuses others) in bits 29-30; 3 is render mode 0 with the materials read from a
        // table in the vertex stage (uMergeLayerMode 3).
        internal const int RenderModeShift = 29;
        internal const int MaterialTableMode = 3;
        internal const string MaterialTableTest = "if (uMergeLayerMode > 2.5)";
        private const int KeyBitsMask = (1 << RenderModeShift) - 1;

        public uint Logical { get; }

        public int LocationCount { get; }

        /// <summary>When false every draw uses the whole program, once it is there (A/B switch).</summary>
        public bool Enabled { get; set; }

        /// <summary>True while the logical program is the bound program.</summary>
        public bool Bound { get; private set; }

        public long VariantSwitches { get; private set; }

        /// <summary>
        /// Sticky policy: keep drawing with the bound variant while it can serve the draw (a superset of the
        /// paths the draw needs), re-evaluating exactly at the start of each pass. Trades some GPU savings for
        /// fewer program switches, which cost CPU in ANGLE. Exact policy: always the smallest variant.
        /// </summary>
        public bool Sticky { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADER_VARIANT_POLICY") == "sticky";

        public long StickyDraws { get; private set; }

        private bool _exactNext = true;
        private int _switchesThisFrame;

        /// <summary>Diagnostics label of the pass issuing draws (see PassNames); switches are counted per pass.</summary>
        public int PassTag { get; set; }

        internal static readonly string[] PassNames = ["other", "staticOpaque", "opaque", "transparent", "glow"];
        private readonly long[] _switchesByPass = new long[5];
        private readonly long[] _drawsByPass = new long[5];
        // Per pass, how often each key bit (and the render mode, slot 31) differed across a variant switch:
        // tells which key distinction forces the switches.
        private readonly long[,] _switchBitsByPass = new long[5, 32];
        private int _drawsThisFrame;
        private double _switchesPerFrame;
        private double _drawsPerFrame;

        /// <summary>Draws no variant was ready for: by the whole program or the stand-in.</summary>
        public long UberDraws { get; private set; }

        public long StandInDraws { get; private set; }

        public long VariantDraws { get; private set; }

        public int Failed { get; private set; }

        public double LinkMilliseconds { get; private set; }

        public int ReadyCount => _variants.Values.Count(variant => variant.Ready);

        public int PendingCount => _pending.Count;

        public object Snapshot() => new
        {
            enabled = Enabled,
            parallelCompile = _parallelCompile,
            builder = _builder is not null,
            builderMs = Math.Round(BuilderMilliseconds, 1),
            uniforms = _bindings.Length,
            variants = _variants.Count,
            ready = ReadyCount,
            pending = PendingCount,
            compiled = CompiledVariants,
            failed = Failed,
            sticky = Sticky,
            valueCompare = ValueCompare,
            uniformSets = _uniformSets,
            uniformSetsUnchanged = _uniformSetsUnchanged,
            uniformCalls = _uniformCalls,
            uniformCallsSkipped = _uniformCallsSkipped,
            replayCalls = _replayCalls,
            replaySkipped = _replaySkipped,
            uniformCallsByName = UniformCallsByName(),
            switches = VariantSwitches,
            switchesPerFrame = Math.Round(_switchesPerFrame, 1),
            drawsPerFrame = Math.Round(_drawsPerFrame, 1),
            stickyDraws = StickyDraws,
            uberDraws = UberDraws,
            variantDraws = VariantDraws,
            linkMs = Math.Round(LinkMilliseconds, 1),
            wholeProgram = _whole is null ? "none" : _whole.Ready ? "ready" : _whole.Started == false ? "not compiled" : _whole.Program == 0 ? "failed" : "compiling",
            standInDraws = StandInDraws,
            withoutSubstitute = _pending.Count(static variant => variant.Key >= 0 && variant.Substitute is null),
            mostCompiles = MostCompiles,
            uberSamplers = _whole is { Ready: true } whole ? ActiveSamplers(whole) : [],
            switchesByPass = PassNames.Select((name, index) => new { pass = name, switches = _switchesByPass[index], draws = _drawsByPass[index], keyBits = SwitchBits(index) }).ToArray(),
            keys = _variants.Values
                .Where(variant => variant.Ready)
                .OrderByDescending(variant => variant.Draws)
                .Take(16)
                .Select(variant => new { key = $"m{variant.Key >> RenderModeShift}:{variant.Key & KeyBitsMask:x}", draws = variant.Draws, samplers = ActiveSamplers(variant) })
                .ToArray(),
        };

        public void UseProgram(uint program)
        {
            if (program != Logical)
            {
                Bound = false;
                if (_glProgram != program)
                {
                    _glProgram = program;
                    _api.RawUseProgram(program);
                }

                return;
            }

            Bound = true;
            _exactNext = true;
            Bind(_current);
        }

        /// <summary>
        /// AR11: a set that repeats the logical value does not make the other variants stale, and a variant is sent a
        /// value only when it differs from the one it last received. The frame-level uniforms are set every frame and
        /// most keep their value, and a material uniform that goes A, B, A across two variants used to be replayed to
        /// both; every skipped call is one ANGLE uniform write and, for the replay, most of a program switch's cost
        /// (<c>Bind</c> was 5.7 % of the render callback in a Bonifacio crowd). LIBFOPSLOP_UNIFORM_VALUE_COMPARE=off
        /// or <c>shaderVariants valueCompare=false</c> sends every set again for an A/B.
        /// </summary>
        public bool ValueCompare { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_UNIFORM_VALUE_COMPARE") != "off";

        private long _uniformSets;
        private long _uniformSetsUnchanged;
        private long _uniformCalls;
        private long _uniformCallsSkipped;

        /// <summary>Uniform writes sent to GL so far, by setters and by variant replay (draw-cost diagnostics).</summary>
        public long UniformWrites => _uniformCalls + _replayCalls;
        private long _replayCalls;
        private long _replaySkipped;

        // Diagnostics: uniform writes sent per logical location (shaderVariants.group.uniformCallsByName).
        private long[]? _callsByLocation;

        private object[] UniformCallsByName()
        {
            var calls = _callsByLocation;
            if (calls is null)
            {
                return [];
            }

            return _bindings
                .Where(binding => calls[binding.Location] > 0)
                .OrderByDescending(binding => calls[binding.Location])
                .Take(40)
                .Select(binding => (object)new { name = binding.Name, calls = calls[binding.Location] })
                .ToArray();
        }

        private static int ComponentsOf(byte kind) => kind == 6 ? Matrix : kind == 1 ? 1 : 4;

        private static bool SameBits(float[] left, int leftOffset, float[] right, int rightOffset, int count) =>
            MemoryMarshal.Cast<float, int>(left.AsSpan(leftOffset, count)).SequenceEqual(MemoryMarshal.Cast<float, int>(right.AsSpan(rightOffset, count)));

        /// <summary>
        /// Brings <paramref name="variant"/> up to the logical value of a location; false when the variant already
        /// holds that value (nothing was sent).
        /// </summary>
        private bool Apply(Variant variant, int location)
        {
            var offset = location * Matrix;
            var kind = _kinds[location];
            var count = ComponentsOf(kind);
            var held = variant.AppliedValues;
            if (ValueCompare && variant.Known[location] && SameBits(held, offset, _values, offset, count))
            {
                return false;
            }

            Array.Copy(_values, offset, held, offset, count);
            variant.Known[location] = true;
            (_callsByLocation ??= new long[LocationCount])[location]++;
            switch (kind)
            {
                case 1:
                    _api.RawUniform1i(location, BitConverter.SingleToInt32Bits(_values[offset]));
                    break;
                case 2:
                case 3:
                case 4:
                case 5:
                    RawFloat(location, kind - 1, _values[offset], _values[offset + 1], _values[offset + 2], _values[offset + 3]);
                    break;
                case 6:
                    var matrix = variant.MatrixScratch ??= new float[Matrix];
                    Array.Copy(_values, offset, matrix, 0, Matrix);
                    _api.RawUniformMatrix4fv(location, 1, false, matrix);
                    break;
            }

            return true;
        }

        /// <summary>Records a logical set and sends it to the bound variant when that variant needs it.</summary>
        private void Commit(int location, bool changed)
        {
            _uniformSets++;
            var current = _current;
            long version;
            if (changed)
            {
                version = ++_version;
                _versions[location] = version;
            }
            else
            {
                _uniformSetsUnchanged++;
                version = _versions[location];
                if (current.Applied[location] == version)
                {
                    return;
                }
            }

            current.Applied[location] = version;
            if (current.Active[location])
            {
                if (Apply(current, location))
                {
                    _uniformCalls++;
                }
                else
                {
                    _uniformCallsSkipped++;
                }
            }
        }

        public void Uniform1i(int location, int value)
        {
            if ((uint)location >= (uint)LocationCount)
            {
                _api.RawUniform1i(location, value);
                return;
            }

            var offset = location * Matrix;
            var bits = BitConverter.Int32BitsToSingle(value);
            var changed = ValueCompare == false
                || _kinds[location] != 1
                || BitConverter.SingleToInt32Bits(_values[offset]) != value;
            _kinds[location] = 1;
            _values[offset] = bits;
            Commit(location, changed);
        }

        public void UniformFloat(int location, int components, float x, float y, float z, float w)
        {
            if ((uint)location >= (uint)LocationCount)
            {
                RawFloat(location, components, x, y, z, w);
                return;
            }

            var kind = (byte)(1 + components);
            var offset = location * Matrix;
            var values = _values;
            var changed = ValueCompare == false
                || _kinds[location] != kind
                || BitConverter.SingleToInt32Bits(values[offset]) != BitConverter.SingleToInt32Bits(x)
                || BitConverter.SingleToInt32Bits(values[offset + 1]) != BitConverter.SingleToInt32Bits(y)
                || BitConverter.SingleToInt32Bits(values[offset + 2]) != BitConverter.SingleToInt32Bits(z)
                || BitConverter.SingleToInt32Bits(values[offset + 3]) != BitConverter.SingleToInt32Bits(w);
            _kinds[location] = kind;
            values[offset] = x;
            values[offset + 1] = y;
            values[offset + 2] = z;
            values[offset + 3] = w;
            Commit(location, changed);
        }

        public void UniformMatrix4(int location, bool transpose, float[] value)
        {
            if ((uint)location >= (uint)LocationCount || transpose || value.Length < Matrix)
            {
                _api.RawUniformMatrix4fv(location, 1, transpose, value);
                return;
            }

            var offset = location * Matrix;
            var changed = ValueCompare == false || _kinds[location] != 6 || SameBits(_values, offset, value, 0, Matrix) == false;
            _kinds[location] = 6;
            Array.Copy(value, 0, _values, offset, Matrix);
            Commit(location, changed);
        }

        private void CountSwitchBits(int pass, Variant? from, Variant to)
        {
            if (from is null || from.Key < 0 || to.Key < 0)
            {
                _switchBitsByPass[pass, 30]++;
                return;
            }

            var difference = (uint)(from.Key ^ to.Key);
            if ((difference >> RenderModeShift) != 0)
            {
                _switchBitsByPass[pass, 31]++;
            }

            difference &= (1u << RenderModeShift) - 1;
            while (difference != 0)
            {
                _switchBitsByPass[pass, System.Numerics.BitOperations.TrailingZeroCount(difference)]++;
                difference &= difference - 1;
            }
        }

        private Dictionary<string, long> SwitchBits(int pass)
        {
            var bits = new Dictionary<string, long>(StringComparer.Ordinal);
            for (var bit = 0; bit < 32; bit++)
            {
                if (_switchBitsByPass[pass, bit] > 0)
                {
                    bits[bit switch { 30 => "uber", 31 => "renderMode", _ => bit.ToString(System.Globalization.CultureInfo.InvariantCulture) }] = _switchBitsByPass[pass, bit];
                }
            }

            return bits;
        }

        /// <summary>Called before each draw while the logical program is bound: picks the variant.</summary>
        public void PrepareDraw(int draws = 1)
        {
            _drawsThisFrame += draws;
            _drawsByPass[(uint)PassTag < (uint)_drawsByPass.Length ? PassTag : 0] += draws;
            Variant? target = null;
            if (Enabled == true)
            {
                var key = ComputeKey();
                if (key >= 0)
                {
                    if (key == _current.Key)
                    {
                        target = _current;
                    }
                    else if (Sticky == true && _exactNext == false && _current.Key >= 0 && CanServe(_current.Key, key))
                    {
                        target = _current;
                        StickyDraws += draws;
                    }
                    else
                    {
                        if (_variants.TryGetValue(key, out var variant) == false)
                        {
                            variant = Request(key);
                        }

                        if (variant is { Ready: true })
                        {
                            target = variant;
                        }
                        else if (variant is not null)
                        {
                            target = FindSubstitute(variant);
                            variant.WaitingDraws += draws;
                            variant.MissingDraws += target is null ? draws : 0;
                        }
                    }
                }
            }

            if (target is null)
            {
                // Lite shading looks the same in the stand-in, all but water
                if (_wholeMissing == false && (_liteShadingLocation < 0 || IntValue(_liteShadingLocation) == 0 || Enabled == false))
                {
                    _wholeMissing = true;
                    LoadWhole();
                }

                target = _whole is { Ready: true } whole ? whole : _standIn;
            }

            _exactNext = false;
            if (ReferenceEquals(target, _current) == false)
            {
                VariantSwitches++;
                _switchesThisFrame++;
                var pass = (uint)PassTag < (uint)_switchesByPass.Length ? PassTag : 0;
                _switchesByPass[pass]++;
                CountSwitchBits(pass, _current, target);
                Bind(target);
            }

            if (target.Key < 0)
            {
                UberDraws += draws;
                StandInDraws += ReferenceEquals(target, _standIn) ? draws : 0;
            }
            else
            {
                VariantDraws += draws;
                target.Draws += draws;
            }
        }

        /// <summary>A ready variant that draws the same picture as one that is still to come: it folds away less.</summary>
        private Variant? FindSubstitute(Variant wanted)
        {
            if (wanted.SubstituteVersion != _readyVersion)
            {
                wanted.SubstituteVersion = _readyVersion;
                wanted.Substitute = null;
                wanted.MissingDraws = 0;
                foreach (var candidate in _variants.Values)
                {
                    if (candidate.Ready && CanServe(candidate.Key, wanted.Key))
                    {
                        wanted.Substitute = candidate;
                        break;
                    }
                }
            }

            return wanted.Substitute;
        }

        /// <summary>Counts the variants that have become ready.</summary>
        public int ReadyVersion => _readyVersion;

        /// <summary>Whether something drawn before would still get the stand-in.</summary>
        public bool NeedsStandIn()
        {
            foreach (var variant in _pending)
            {
                if (variant.Key < 0 || FindSubstitute(variant) is null)
                {
                    return true;
                }
            }

            return false;
        }

        private void LoadWhole()
        {
            if (_whole is null)
            {
                _whole = new Variant(-1, 0).Initialize(LocationCount);
                TryLoadCached(_whole);
            }
        }

        /// <summary>
        /// Call once at the start of each frame: forgets the tracked GL program (other code may have bound one
        /// between frames) and advances background links. With parallel compile <see cref="MostCompiles"/> links run at
        /// once (<see cref="SelectNext"/> says which); without it a <see cref="GlProgramBuilder"/> makes one after the other, and where
        /// there is none either, one variant links synchronously per frame.
        /// </summary>
        public void Pump()
        {
            _glProgram = uint.MaxValue;
            _switchesPerFrame = (_switchesPerFrame * 0.9) + (_switchesThisFrame * 0.1);
            _drawsPerFrame = (_drawsPerFrame * 0.9) + (_drawsThisFrame * 0.1);
            _switchesThisFrame = 0;
            PassTag = 0;
            _drawsThisFrame = 0;
            if (_wholeMissing)
            {
                // Not for the few frames before lite mode is on, or between two of its programs
                _wholeMissing = false;
                if (++_wholeMissingFrames == WholeMissingFrames && _whole is { Started: false } whole)
                {
                    _pending.Add(whole);
                }
            }

            if (_pending.Count == 0)
            {
                return;
            }

            // A compile keeps a processor busy for seconds, at a priority above the frame's own threads where there are only two
            var startBudget = 1;
            if (_parallelCompile || _builder is not null)
            {
                startBudget = _parallelCompile ? MostCompiles : 1;
                foreach (var variant in _pending)
                {
                    if (variant.Started)
                    {
                        startBudget--;
                    }
                }
            }

            while (startBudget > 0 && FindNext() is { } next)
            {
                startBudget--;
                next.Started = true;
                Start(next);
                if (next.Program == 0 && next.Build is null)
                {
                    _pending.Remove(next);
                    Failed++;
                }
            }

            for (var index = 0; index < _pending.Count; index++)
            {
                var variant = _pending[index];
                if (variant.Started == false)
                {
                    continue;
                }

                if (variant.Build is { } build)
                {
                    if (build.IsDone == false)
                    {
                        continue;
                    }

                    variant.Build = null;
                    if (build.Program is not { } program)
                    {
                        // Then here, as without a builder
                        _builder?.Dispose();
                        _builder = null;
                        variant.Started = false;
                        continue;
                    }

                    variant.Program = program;
                    variant.IsStored = true;
                    BuilderMilliseconds += build.Milliseconds;
                }
                else if (_parallelCompile == true)
                {
                    _api.GetProgramiv(variant.Program, CompletionStatusKhr, out var complete);
                    if (complete == 0)
                    {
                        continue;
                    }
                }

                _pending.RemoveAt(index--);
                Finish(variant);
            }
        }

        private Variant? FindNext()
        {
            var waiting = _pending.Where(static variant => variant.Started == false).ToArray();
            if (waiting.Length == 0)
            {
                return null;
            }

            return waiting[SelectNext(waiting.Select(static variant => (variant.Key, variant.MissingDraws, variant.WaitingDraws)).ToArray())];
        }

        /// <summary>
        /// What to compile next. A variant also serves the draws of narrower ones, so the first is the one that ends the
        /// stand-in for most draws; once none of them needs it, the one most draws are waiting for. The whole program (-1) is the last.
        /// </summary>
        internal static int SelectNext(ReadOnlySpan<(int Key, long Missing, long Waiting)> variants)
        {
            var best = 0;
            var bestValue = (long.MinValue, long.MinValue);
            for (var index = 0; index < variants.Length; index++)
            {
                var (key, _, waiting) = variants[index];
                var value = (-1L, 0L);
                if (key >= 0)
                {
                    var served = 0L;
                    foreach (var (wanted, missing, _) in variants)
                    {
                        served += wanted >= 0 && missing > 0 && CanServe(key, wanted) ? missing : 0;
                    }

                    value = (served, waiting);
                }

                if (value.CompareTo(bestValue) > 0)
                {
                    (best, bestValue) = (index, value);
                }
            }

            return best;
        }

        /// <summary>Ends the building; also when the context is lost.</summary>
        public void StopBuilding()
        {
            _builder?.Dispose();
            _builder = null;
        }

        public void Delete()
        {
            StopBuilding();
            foreach (var variant in _variants.Values)
            {
                if (variant.Program != 0)
                {
                    _api.DeleteProgram(variant.Program);
                    variant.Program = 0;
                }
            }

            if (_whole is { Program: not 0 } whole)
            {
                _api.DeleteProgram(whole.Program);
                whole.Program = 0;
            }

            _variants.Clear();
            _pending.Clear();
        }

        private int ComputeKey()
        {
            var renderMode = _renderModeLocation >= 0 ? BitConverter.SingleToInt32Bits(_values[_renderModeLocation * Matrix]) : 0;
            if ((uint)renderMode > 2)
            {
                return -1;
            }

            var bits = 0;
            // The mask pass (0 scene, 1 water-exclusion mask, 2 glow, 3 glow suppression) is part of every key:
            // the glow passes stop right after the base sample, which the compiler only sees with a constant.
            // Glow and suppression share one alpha-only program (key 2, see SpecializeFragment): transparent glow
            // alternates the two in alpha order, which cost two program switches per glowing blend face.
            if (_maskPassLocation >= 0)
            {
                var maskPass = _values[_maskPassLocation * Matrix];
                if (maskPass is not (0f or 1f or 2f or 3f))
                {
                    return -1;
                }

                bits |= (_alphaOnlyMerge ? Math.Min((int)maskPass, AlphaOnlyMaskPass) : (int)maskPass) << MaskPassShift;
            }

            foreach (var key in _keyUniforms)
            {
                // Mode-specific uniforms are dead code in the other modes; leaving them out of the key keeps a
                // terrain or water value that lingers in the mirror from splitting the prim variants.
                if ((key.Bit == TerrainPbrBit && renderMode != 1)
                    || ((key.Bit == WaterReflectionBit || key.Bit == WaterRefractionBit) && renderMode != 2)
                    || ((key.Bit == OcclusionZeroBit || key.Bit == EmissiveZeroBit || key.Bit == PlainCoordinatesBit) && renderMode != 0))
                {
                    continue;
                }

                var zero = true;
                for (var index = 0; index < key.Locations.Length; index++)
                {
                    var raw = _values[key.Locations[index] * Matrix];
                    if (key.IsFloat[index] ? raw != 0f : BitConverter.SingleToInt32Bits(raw) != 0)
                    {
                        zero = false;
                        break;
                    }
                }

                if (zero == true)
                {
                    bits |= 1 << key.Bit;
                }
            }

            if (renderMode == 0 && _materialFlagsLocation >= 0)
            {
                var flags = _materialFlagsLocation * Matrix;
                if (_values[flags + 1] == 0f)
                {
                    bits |= 1 << NoNormalMapBit;
                }

                if (_values[flags + 2] == 0f)
                {
                    bits |= 1 << NoSpecularMapBit;
                }

                // An untextured draw (x < 0.5) never reaches sampleBaseTexture, so the array and 2D variants render it
                // alike: it keeps the bound variant's choice instead of switching program between textured neighbours.
                var baseFlag = _values[flags];
                if (baseFlag > 1.5f
                    || (baseFlag < 0.5f && _current.Key >= 0 && (_current.Key & (1 << BaseArrayBit)) != 0))
                {
                    bits |= 1 << BaseArrayBit;
                }
            }

            var lights = IntValue(_lightCountLocation);
            if (lights is > 0 and <= 2)
            {
                bits |= 1 << LightSlotShift;
            }
            else if (lights is > 2 and <= 4)
            {
                bits |= 2 << LightSlotShift;
            }

            if (IntValue(_spotCountLocation) == 1)
            {
                bits |= 1 << SingleSpotBit;
            }

            var probes = IntValue(_probeCountLocation);
            if (probes == 1)
            {
                bits |= 1 << ProbeSlotShift;
            }
            else if (probes == 2)
            {
                bits |= 2 << ProbeSlotShift;
            }

            if (IntValue(_environmentCountLocation) <= 1)
            {
                bits |= 1 << SingleEnvironmentBit;
            }

            if (_liteShadingLocation >= 0)
            {
                bits = ApplyLiteShading(bits, renderMode, IntValue(_liteShadingLocation));
            }

            // The glow (2) and glow-suppression (3) passes return right after the base/emissive sample, so the
            // lighting, probe, projector and debug bits cannot change their code; keeping them split one glow pass
            // into a program switch on every fourth draw. Only the bits that still remove a sampler stay. Both
            // passes write alpha only and the normal map changes rgb and the normal, never alpha, so they always
            // take the no-normal-map program (the suppression pass otherwise split on it and kept the sampler).
            var collapsed = CollapseAlphaOnlyPass(bits, renderMode);
            var program = renderMode == 0 && _mergeLayerModeLocation >= 0 && _values[_mergeLayerModeLocation * Matrix] > 2.5f ? MaterialTableMode : renderMode;
            return (program << RenderModeShift) | collapsed;
        }

        /// <summary>
        /// Adds the lite shading level to a key. The lite path (prims and terrain, no debug view) never reads the
        /// mirror, probes, screen-space reflection, irradiance pass, point shadow, environment cubes or the normal,
        /// specular and occlusion maps, so those bits take one fixed value: draws that differ only in them share a
        /// program instead of switching.
        /// </summary>
        internal static int ApplyLiteShading(int bits, int renderMode, int level)
        {
            if (level is < 1 or > 3)
            {
                return bits;
            }

            bits |= level << LiteShadingShift;
            if (renderMode == 2 || (bits & (1 << DebugZeroBit)) == 0)
            {
                return bits;
            }

            bits |= (1 << MirrorZeroBit) | (1 << ProbesZeroBit) | (1 << SsrZeroBit) | (1 << IrradiancePassZeroBit)
                | (1 << PointShadowZeroBit) | (1 << SingleEnvironmentBit);
            bits = (bits & ~(3 << ProbeSlotShift)) | (1 << ProbeSlotShift);
            if (renderMode == 0)
            {
                bits |= (1 << OcclusionZeroBit) | (1 << NoNormalMapBit) | (1 << NoSpecularMapBit);
            }

            return bits;
        }

        internal static int CollapseAlphaOnlyPass(int bits, int renderMode)
        {
            if ((bits >> MaskPassShift & 3) < 2)
            {
                return bits;
            }

            bits &= (3 << MaskPassShift) | (1 << SkinZeroBit) | (1 << EmissiveZeroBit) | (1 << BaseArrayBit) | (1 << PlainCoordinatesBit);
            return renderMode == 0 ? bits | (1 << NoNormalMapBit) : bits;
        }

        /// <summary>
        /// True when the variant compiled for <paramref name="bound"/> renders a draw whose exact key is
        /// <paramref name="wanted"/> identically: same render mode, every uniform it turned into a constant zero is
        /// zero for the draw, and at least as many light/projector/probe/cube slots.
        /// </summary>
        internal static bool CanServe(int bound, int wanted)
        {
            if ((bound >> RenderModeShift) != (wanted >> RenderModeShift)
                || ((bound >> MaskPassShift) & 3) != ((wanted >> MaskPassShift) & 3))
            {
                return false;
            }

            if ((bound & ZeroBitsMask & ~wanted) != 0
                || ((bound ^ wanted) & ((1 << BaseArrayBit) | (3 << LiteShadingShift))) != 0)
            {
                return false;
            }

            static int LightSlots(int key) => ((key >> LightSlotShift) & 3) switch { 1 => 2, 2 => 4, _ => 8 };
            static int ProbeSlots(int key) => ((key >> ProbeSlotShift) & 3) switch { 1 => 1, 2 => 2, _ => 4 };
            static int SpotSlots(int key) => (key & (1 << SingleSpotBit)) != 0 ? 1 : 2;
            static int EnvironmentSlots(int key) => (key & (1 << SingleEnvironmentBit)) != 0 ? 1 : 2;
            // A count the draw has at zero needs no slots, whatever its (unused) bucket bits say.
            return ((wanted & (1 << LightsZeroBit)) != 0 || LightSlots(bound) >= LightSlots(wanted))
                && ((wanted & (1 << ProbesZeroBit)) != 0 || ProbeSlots(bound) >= ProbeSlots(wanted))
                && ((wanted & (1 << SpotsZeroBit)) != 0 || SpotSlots(bound) >= SpotSlots(wanted))
                && EnvironmentSlots(bound) >= EnvironmentSlots(wanted);
        }

        private int IntValue(int location)
        {
            return location >= 0 ? BitConverter.SingleToInt32Bits(_values[location * Matrix]) : int.MaxValue;
        }

        /// <summary>Time the builder's thread has worked.</summary>
        public double BuilderMilliseconds { get; private set; }

        /// <summary>Variants compiled from source this session (the binary cache had no entry for them).</summary>
        public int CompiledVariants { get; private set; }

        private Variant? Request(int key)
        {
            if (_variants.Count >= MaximumVariants)
            {
                return null;
            }

            var variant = new Variant(key, 0).Initialize(LocationCount);
            _variants[key] = variant;
            if (TryLoadCached(variant) == false)
            {
                _pending.Add(variant);
            }

            return variant;
        }

        private (string Vertex, string Fragment) SourcesOf(Variant variant)
        {
            var (vertex, fragment) = variant.Key < 0
                ? (_vertexSource, AfterVersion(_fragmentSource, _bindingTag + "\n"))
                : (SpecializeVertex(_vertexSource, variant.Key), SpecializeFragment(variant.Key));
            return _numbersInSource
                ? (NumberUniforms(vertex, _bindings), NumberUniforms(fragment, _bindings))
                : (vertex, fragment);
        }

        /// <summary>Takes the program an earlier session has stored, which is ready at once (about half a millisecond).</summary>
        private bool TryLoadCached(Variant variant)
        {
            var (vertex, fragment) = SourcesOf(variant);
            variant.CacheKey = GlProgramBinaryCache.ComputeKey(_api, vertex, fragment);
            var started = Stopwatch.GetTimestamp();
            variant.Program = GlProgramBinaryCache.TryLoad(_api, variant.CacheKey);
            LinkMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (variant.Program == 0)
            {
                return false;
            }

            variant.Started = true;
            variant.FromCache = true;
            Finish(variant);
            return true;
        }

        private void Start(Variant variant)
        {
            var (vertex, fragment) = SourcesOf(variant);
            var cacheKey = variant.CacheKey;
            var started = Stopwatch.GetTimestamp();
            variant.CompileStarted = started;
            CompiledVariants++;
            if (_builder is { } builder)
            {
                variant.Build = builder.Start(api =>
                {
                    var built = Link(api, vertex, fragment, cacheKey);
                    // Waits for the result, which only then is there for the other context
                    api.GetProgramiv(built, OpenGlApi.LinkStatus, out var linked);
                    if (linked != 0)
                    {
                        GlProgramBinaryCache.Store(api, built, cacheKey);
                    }

                    api.Finish?.Invoke();
                    return built;
                });
                return;
            }

            variant.Program = Link(_api, vertex, fragment, cacheKey);
            LinkMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        private uint Link(OpenGlApi api, string vertex, string fragment, string? cacheKey)
        {
            var vertexShader = Compile(api, OpenGlApi.VertexShader, vertex);
            var fragmentShader = Compile(api, OpenGlApi.FragmentShader, fragment);
            var program = api.CreateProgram();
            api.AttachShader(program, vertexShader);
            api.AttachShader(program, fragmentShader);
            WorldViewport.BindWorldAttributeLocations(api, program);
            if (_numbersInSource == false)
            {
                foreach (var (name, location) in _bindings)
                {
                    api.BindUniformLocationChromium!(program, location, name);
                }
            }

            GlProgramBinaryCache.PrepareForLink(api, program, cacheKey);
            api.LinkProgram(program);
            // Flag the shaders for deletion; they go away with the program.
            api.DeleteShader(vertexShader);
            api.DeleteShader(fragmentShader);
            return program;
        }

        private void Finish(Variant variant)
        {
            var started = Stopwatch.GetTimestamp();
            _api.GetProgramiv(variant.Program, OpenGlApi.LinkStatus, out var linked);
            var active = linked != 0 ? ActiveFor(variant.Program) : null;
            LinkMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (active is null)
            {
                var log = new StringBuilder(2048);
                _api.GetProgramInfoLog(variant.Program, log.Capacity, out _, log);
                DiagnosticsHub.Record("renderer", "Shader variant rejected.", new
                {
                    key = variant.Key,
                    linked = linked != 0,
                    log = log.ToString(),
                });
                _api.DeleteProgram(variant.Program);
                variant.Program = 0;
                Failed++;
                return;
            }

            if (variant.FromCache == false)
            {
                if (variant.IsStored == false)
                {
                    GlProgramBinaryCache.Store(_api, variant.Program, variant.CacheKey);
                }

                // A variant compiled from source costs the graphics layer's compiler thread a few hundred
                // milliseconds of a processor; which keys those are, and when, says what to warm or merge.
                DiagnosticsHub.Record("renderer", "Shader variant compiled.", new
                {
                    key = variant.Key,
                    bits = "0x" + variant.Key.ToString("X8"),
                    cacheKey = variant.CacheKey,
                    milliseconds = Math.Round(Stopwatch.GetElapsedTime(variant.CompileStarted).TotalMilliseconds, 1),
                    variants = _variants.Count,
                });
            }

            variant.Active = active;
            variant.Ready = true;
            _readyVersion++;
        }

        /// <summary>
        /// Which mirrored locations are live in <paramref name="program"/>; null when a uniform landed on a
        /// location other than the uber program's (the binding did not take), which disqualifies the variant.
        /// </summary>
        /// <summary>
        /// Active sampler uniforms of a linked variant. ANGLE re-applies every active sampler whenever any texture
        /// binding changes, so this is the per-texture-change cost driver.
        /// </summary>
        private string[] ActiveSamplers(Variant variant)
        {
            if (variant.ActiveSamplerNames is { } cached)
            {
                return cached;
            }

            var names = _bindings
                .Where(binding => variant.Active.Length > binding.Location
                    && variant.Active[binding.Location]
                    && _types.TryGetValue(binding.Name, out var type)
                    && type.Contains("sampler", StringComparison.Ordinal))
                .Select(binding => binding.Name)
                .ToArray();
            variant.ActiveSamplerNames = names;
            return names;
        }

        private bool[]? ActiveFor(uint program)
        {
            var active = new bool[LocationCount];
            foreach (var (name, location) in _bindings)
            {
                var actual = _api.RawGetUniformLocation(program, name);
                if (actual == location)
                {
                    active[location] = true;
                }
                else if (actual != -1)
                {
                    return null;
                }
            }

            return active;
        }

        private static string ReplaceUniforms(string source, Dictionary<string, string> constants)
        {
            return s_uniformDeclaration.Replace(source, match =>
            {
                var name = match.Groups["name"].Value;
                if (constants.TryGetValue(name, out var value) == false)
                {
                    return match.Value;
                }

                var type = match.Groups["type"].Value;
                var literal = type switch
                {
                    "float" => value + ".0",
                    "bool" => value == "0" ? "false" : "true",
                    _ => value,
                };
                return $"const {type} {name} = {literal};";
            });
        }

        /// <summary>The vertex stage only specializes the skinning switch; everything else stays a uniform.</summary>
        internal const string ExtraCoordinate1Assignment = "vTextureCoordinate1 = aTextureCoordinate1;";
        internal const string ExtraCoordinate2Assignment = "vTextureCoordinate2 = aTextureCoordinate2;";
        internal const string ExtraCoordinate3Assignment = "vTextureCoordinate3 = aTextureCoordinate3;";

        /// <summary>
        /// The vertex stage of a variant: without the skin palette for unskinned draws, without the particle
        /// billboard branch and the three extra texture coordinate sets when nothing reads them
        /// (<see cref="PlainCoordinatesBit"/>), and without the layer-merge lookup when the base texture is not an
        /// array page. Each removes attribute reads and outputs the rasteriser would carry for every vertex; with
        /// all three the geometry stages of a prim draw cost what the depth-only pre-pass program costs.
        /// </summary>
        internal static string SpecializeVertex(string source, int key)
        {
            Dictionary<string, string>? constants = null;
            var tableDraw = (key >> RenderModeShift) == MaterialTableMode;
            source = source.Replace(MaterialTableTest, tableDraw ? "if (true)" : "if (false)", StringComparison.Ordinal);
            if ((key & (1 << SkinZeroBit)) != 0)
            {
                (constants ??= new Dictionary<string, string>(StringComparer.Ordinal))["uSkinEnabled"] = "0";
            }

            if ((key & (1 << BaseArrayBit)) == 0)
            {
                // A layer-merged draw samples an array page, so without one the mode is always zero.
                (constants ??= new Dictionary<string, string>(StringComparer.Ordinal))["uMergeLayerMode"] = "0";
            }

            if ((key & (1 << PlainCoordinatesBit)) != 0)
            {
                (constants ??= new Dictionary<string, string>(StringComparer.Ordinal))["uParticleInstancing"] = "0";
                source = source
                    .Replace(ExtraCoordinate1Assignment, "vTextureCoordinate1 = vec2(0.0);", StringComparison.Ordinal)
                    .Replace(ExtraCoordinate2Assignment, "vTextureCoordinate2 = vec2(0.0);", StringComparison.Ordinal)
                    .Replace(ExtraCoordinate3Assignment, "vTextureCoordinate3 = vec2(0.0);", StringComparison.Ordinal);
            }

            return constants is null ? source : ReplaceUniforms(source, constants);
        }

        private string SpecializeFragment(int key)
        {
            var tableDraw = key >> RenderModeShift == MaterialTableMode;
            var renderMode = tableDraw ? 0 : key >> RenderModeShift;
            var constants = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["uRenderMode"] = renderMode.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            if (tableDraw)
            {
                // The vertex stage has done these; what is left of transformUv folds away
                constants["uTextureRotation"] = "0";
                constants["uFlipTextureV"] = "0";
                constants["uFlipTextureInputV"] = "0";
            }

            if (_liteShadingLocation >= 0)
            {
                constants["uLiteShading"] = ((key >> LiteShadingShift) & 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            var maskPass = (key >> MaskPassShift) & 3;
            var alphaOnly = maskPass == AlphaOnlyMaskPass && _alphaOnlyMerge;
            if (_maskPassLocation >= 0 && alphaOnly == false)
            {
                constants["uWaterExclusionMaskPass"] = maskPass.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            foreach (var spec in _keyUniforms)
            {
                if ((key & (1 << spec.Bit)) != 0)
                {
                    foreach (var name in spec.Names)
                    {
                        constants[name] = "0";
                    }
                }
            }

            var specialized = ReplaceUniforms(_fragmentSource, constants);
            if (alphaOnly)
            {
                // The mask pass stays a uniform (2 glow, 3 suppression); the glow branch returns for 2, and the
                // suppression return becomes unconditional, so the lighting after it still folds away.
                specialized = specialized.Replace(SuppressionPassTest, "if (true)", StringComparison.Ordinal);
            }
            if ((key & (1 << NoNormalMapBit)) != 0)
            {
                specialized = specialized.Replace("uMaterialFlags.y", "0.0", StringComparison.Ordinal);
            }

            if ((key & (1 << NoSpecularMapBit)) != 0)
            {
                specialized = specialized.Replace("uMaterialFlags.z", "0.0", StringComparison.Ordinal);
            }

            // sampleBaseTexture's array test becomes a constant, so the unused base sampler folds away.
            specialized = specialized.Replace(BaseArrayTest, (key & (1 << BaseArrayBit)) != 0 ? "true" : "false", StringComparison.Ordinal);

            var defines = new StringBuilder();
            defines.Append(_bindingTag).Append('\n');
            var lightSlots = ((key >> LightSlotShift) & 3) switch { 1 => 2, 2 => 4, _ => 8 };
            defines.Append("#define WORLD_LIGHT_SLOTS ").Append(lightSlots).Append('\n');
            if ((key & (1 << SingleSpotBit)) != 0)
            {
                defines.Append("#define WORLD_SPOT_SLOTS 1\n");
            }

            var probeSlots = ((key >> ProbeSlotShift) & 3) switch { 1 => 1, 2 => 2, _ => 4 };
            defines.Append("#define WORLD_PROBE_SLOTS ").Append(probeSlots).Append('\n');
            if ((key & (1 << SingleEnvironmentBit)) != 0)
            {
                defines.Append("#define WORLD_ENVIRONMENT_SLOTS 1\n");
            }

            // The binding table is part of the program binary's identity
            return AfterVersion(specialized, defines.ToString());
        }

        private static uint Compile(OpenGlApi api, uint kind, string source)
        {
            var shader = api.CreateShader(kind);
            // Up to its end mark: how many bytes a character takes differs by system (UTF-8 off Windows)
            api.ShaderSource(shader, 1, [source], [-1]);
            api.CompileShader(shader);
            return shader;
        }

        private void Bind(Variant variant)
        {
            _current = variant;
            if (_glProgram != variant.Program)
            {
                _glProgram = variant.Program;
                _api.RawUseProgram(variant.Program);
            }

            // Replay what changed in the logical program since this variant last saw it.
            var applied = variant.Applied;
            var active = variant.Active;
            for (var location = 0; location < LocationCount; location++)
            {
                var version = _versions[location];
                if (applied[location] == version)
                {
                    continue;
                }

                applied[location] = version;
                if (active[location] == false)
                {
                    continue;
                }

                if (Apply(variant, location))
                {
                    _replayCalls++;
                }
                else
                {
                    _replaySkipped++;
                }
            }
        }

        private void RawFloat(int location, int components, float x, float y, float z, float w)
        {
            switch (components)
            {
                case 1:
                    _api.RawUniform1f(location, x);
                    break;
                case 2:
                    _api.RawUniform2f(location, x, y);
                    break;
                case 3:
                    _api.RawUniform3f(location, x, y, z);
                    break;
                default:
                    _api.RawUniform4f(location, x, y, z, w);
                    break;
            }
        }

        /// <summary>Where the logical program has a uniform, whether or not the bound variant reads it; -1 when it has none.</summary>
        public int LocationOf(string name) => _locations.GetValueOrDefault(name, -1);

        private sealed record KeyUniform(int Bit, int[] Locations, bool[] IsFloat, string[] Names);

        private sealed class Variant(int key, uint program)
        {
            public int Key { get; } = key;

            public uint Program { get; set; } = program;

            public bool Ready { get; set; }

            public bool Started { get; set; }

            public bool FromCache { get; set; }

            /// <summary>Its binary has been written already.</summary>
            public bool IsStored { get; set; }

            public string? CacheKey { get; set; }

            /// <summary>While the builder makes it.</summary>
            public GlProgramBuilder.Job? Build { get; set; }

            public long CompileStarted { get; set; }

            public bool[] Active { get; set; } = [];

            public string[]? ActiveSamplerNames { get; set; }

            public long[] Applied { get; private set; } = [];

            /// <summary>The value this program last received per location, and whether it has received one at all.</summary>
            public float[] AppliedValues { get; private set; } = [];

            public bool[] Known { get; private set; } = [];

            public float[]? MatrixScratch { get; set; }

            public long Draws { get; set; }

            /// <summary>Draws that had to do with another program so far.</summary>
            public long WaitingDraws { get; set; }

            /// <summary>Those of them for which there was none with the same picture.</summary>
            public long MissingDraws { get; set; }

            public Variant? Substitute { get; set; }

            public int SubstituteVersion { get; set; } = -1;

            public Variant Initialize(int locationCount)
            {
                Applied = new long[locationCount];
                AppliedValues = new float[locationCount * Matrix];
                Known = new bool[locationCount];
                return this;
            }
        }
    }
}

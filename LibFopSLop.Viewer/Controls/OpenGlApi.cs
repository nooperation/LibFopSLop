using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace LibFopSLop.Avalonia.Controls
{
    internal sealed partial class OpenGlApi
    {
        public const uint ArrayBuffer = 0x8892;
        public const uint ElementArrayBuffer = 0x8893;
        // GLES 3.0 copy targets for glCopyBufferSubData (static arena growth).
        public const uint CopyReadBuffer = 0x8F36;
        public const uint CopyWriteBuffer = 0x8F37;
        // GLES 3.0 glMapBufferRange access bit (diagnostics readback of the static arena).
        public const uint MapReadBit = 0x0001;
        // GLES 3.0 pixel-pack buffer target and its read usage (asynchronous glReadPixels).
        public const uint PixelPackBuffer = 0x88EB;
        public const uint StreamRead = 0x88E1;
        // GLES 3.0 sync objects: poll a fence before mapping a read-back so the map never waits on the GPU.
        public const uint SyncGpuCommandsComplete = 0x9117;
        public const uint AlreadySignaled = 0x911A;
        public const uint ConditionSatisfied = 0x911C;
        public const uint StaticDraw = 0x88E4;
        public const uint DynamicDraw = 0x88E8;
        public const uint Float = 0x1406;
        public const uint UnsignedInt = 0x1405;
        public const uint Lines = 0x0001;
        public const uint Triangles = 0x0004;
        public const uint VertexShader = 0x8B31;
        public const uint FragmentShader = 0x8B30;
        public const uint CompileStatus = 0x8B81;
        public const uint LinkStatus = 0x8B82;
        public const uint ColorBufferBit = 0x00004000;
        public const uint DepthBufferBit = 0x00000100;
        public const uint DepthTest = 0x0B71;
        public const uint PolygonOffsetFill = 0x8037;
        public const uint LessOrEqual = 0x0203;
        public const uint Greater = 0x0204;
        public const uint GreaterOrEqual = 0x0206;
        public const uint Always = 0x0207;
        public const uint CullFaceCapability = 0x0B44;
        public const uint Front = 0x0404;
        public const uint Back = 0x0405;
        public const uint Framebuffer = 0x8D40;
        public const uint ReadFramebuffer = 0x8CA8;
        public const uint DrawFramebuffer = 0x8CA9;
        public const uint Texture2D = 0x0DE1;
        public const uint Texture2DArray = 0x8C1A;
        public const uint MaxArrayTextureLayers = 0x88FF;
        public const uint CubeMap = 0x8513;
        public const uint CubeMapPositiveX = 0x8515;
        public const uint ColorAttachment0 = 0x8CE0;
        public const uint DepthAttachment = 0x8D00;
        public const uint DepthComponent16 = 0x81A5;
        public const uint DepthComponent24 = 0x81A6;
        public const uint DepthComponent = 0x1902;
        public const uint UnsignedShort = 0x1403;
        public const uint Byte = 0x1400;
        public const uint HalfFloat = 0x140B;
        public const uint FramebufferComplete = 0x8CD5;
        public const uint ClampToEdge = 0x812F;
        public const uint Repeat = 0x2901;
        public const uint TextureWrapS = 0x2802;
        public const uint TextureWrapT = 0x2803;
        public const uint TextureMinFilter = 0x2801;
        public const uint TextureMagFilter = 0x2800;
        public const uint TextureMaxLevel = 0x813D;
        public const uint TextureBaseLevel = 0x813C;
        // EXT_texture_filter_anisotropic: texture parameter and the advertised maximum query.
        public const uint TextureMaxAnisotropy = 0x84FE;
        public const uint MaxTextureMaxAnisotropy = 0x84FF;
        public const uint OutOfMemory = 0x0505;
        public const int Nearest = 0x2600;
        public const int Linear = 0x2601;
        public const int LinearMipmapLinear = 0x2703;
        public const int Rgba = 0x1908;
        public const int Rgba32F = 0x8814;
        public const int Rgba16F = 0x881A;
        public const uint UnsignedByte = 0x1401;
        public const uint Texture0 = 0x84C0;
        public const uint Blend = 0x0BE2;
        public const uint ScissorTest = 0x0C11;
        public const uint Zero = 0x0000;
        public const uint One = 0x0001;
        public const uint SourceColor = 0x0300;
        public const uint OneMinusSourceColor = 0x0301;
        public const uint SourceAlpha = 0x0302;
        public const uint OneMinusSourceAlpha = 0x0303;
        public const uint DestinationColor = 0x0306;
        public const uint OneMinusDestinationColor = 0x0307;
        public const uint PackAlignment = 0x0D05;
        public const uint UnpackAlignment = 0x0CF5;
        public const uint Extensions = 0x1F03;
        public const uint Renderer = 0x1F01;
        public const uint Version = 0x1F02;
        // Program binaries (GLES 3.0 core / OES_get_program_binary): cached linked programs.
        public const uint ProgramBinaryRetrievableHint = 0x8257;
        public const uint ProgramBinaryLength = 0x8741;
        public const uint NumProgramBinaryFormats = 0x87FE;
        // S3TC internal formats exposed through GL_EXT_texture_compression_s3tc (ANGLE/D3D).
        public const int Dxt1Rgb = 0x83F0;
        public const int Dxt5Rgba = 0x83F3;
        // EXT_disjoint_timer_query tokens (GPU stage timing).
        public const uint TimeElapsed = 0x88BF;
        public const uint QueryResult = 0x8866;
        public const uint QueryResultAvailable = 0x8867;
        // GL_GPU_DISJOINT_EXT: glGetIntegerv reports (and clears) whether timer results since the last check are invalid.
        public const uint GpuDisjoint = 0x8FBB;
        // Occlusion query target: any fragment passes the depth test.
        public const uint AnySamplesPassed = 0x8C2F;

        public OpenGlApi(GlInterface gl)
        {
            GenVertexArrays = Load<GlGenVertexArrays>(gl, "glGenVertexArrays");
            BindVertexArray = Load<GlBindVertexArray>(gl, "glBindVertexArray");
            DeleteVertexArrays = Load<GlDeleteVertexArrays>(gl, "glDeleteVertexArrays");
            GenBuffers = Load<GlGenBuffers>(gl, "glGenBuffers");
            BindBuffer = Load<GlBindBuffer>(gl, "glBindBuffer");
            RawBufferData = Load<GlBufferData>(gl, "glBufferData");
            RawBufferSubData = Load<GlBufferSubData>(gl, "glBufferSubData");
            RawDeleteBuffers = Load<GlDeleteBuffers>(gl, "glDeleteBuffers");
            RawCopyBufferSubData = TryLoad<GlCopyBufferSubData>(gl, "glCopyBufferSubData");
            // Routed so the Develop > Wireframe view can mirror element-buffer uploads into line buffers; each
            // route is a single null check while the view is off.
            BufferData = BufferDataRouted;
            BufferSubData = BufferSubDataRouted;
            DeleteBuffers = DeleteBuffersRouted;
            CopyBufferSubData = RawCopyBufferSubData is null ? null : CopyBufferSubDataRouted;
            MapBufferRange = TryLoad<GlMapBufferRange>(gl, "glMapBufferRange");
            UnmapBuffer = TryLoad<GlUnmapBuffer>(gl, "glUnmapBuffer");
            FenceSync = TryLoad<GlFenceSync>(gl, "glFenceSync");
            ClientWaitSync = TryLoad<GlClientWaitSync>(gl, "glClientWaitSync");
            DeleteSync = TryLoad<GlDeleteSync>(gl, "glDeleteSync");
            Finish = TryLoad<GlFinish>(gl, "glFinish");
            EnableVertexAttribArray = Load<GlEnableVertexAttribArray>(gl, "glEnableVertexAttribArray");
            DisableVertexAttribArray = Load<GlEnableVertexAttribArray>(gl, "glDisableVertexAttribArray");
            VertexAttribPointer = Load<GlVertexAttribPointer>(gl, "glVertexAttribPointer");
            CreateShader = Load<GlCreateShader>(gl, "glCreateShader");
            ShaderSource = Load<GlShaderSource>(gl, "glShaderSource");
            CompileShader = Load<GlCompileShader>(gl, "glCompileShader");
            GetShaderiv = Load<GlGetShaderiv>(gl, "glGetShaderiv");
            GetShaderInfoLog = Load<GlGetShaderInfoLog>(gl, "glGetShaderInfoLog");
            DeleteShader = Load<GlDeleteShader>(gl, "glDeleteShader");
            CreateProgram = Load<GlCreateProgram>(gl, "glCreateProgram");
            AttachShader = Load<GlAttachShader>(gl, "glAttachShader");
            BindAttribLocation = Load<GlBindAttribLocation>(gl, "glBindAttribLocation");
            LinkProgram = Load<GlLinkProgram>(gl, "glLinkProgram");
            GetProgramiv = Load<GlGetProgramiv>(gl, "glGetProgramiv");
            GetProgramInfoLog = Load<GlGetProgramInfoLog>(gl, "glGetProgramInfoLog");
            DeleteProgram = Load<GlDeleteProgram>(gl, "glDeleteProgram");
            RawUseProgram = Load<GlUseProgram>(gl, "glUseProgram");
            UseProgram = UseProgramRouted;
            RawGetUniformLocation = Load<GlGetUniformLocation>(gl, "glGetUniformLocation");
            GetUniformLocation = (program, name) => VariantGroup is { } group && group.Logical == program ? group.LocationOf(name) : RawGetUniformLocation(program, name);
            RawUniformMatrix4fv = Load<GlUniformMatrix4fv>(gl, "glUniformMatrix4fv");
            RawUniform1i = Load<GlUniform1i>(gl, "glUniform1i");
            RawUniform1f = Load<GlUniform1f>(gl, "glUniform1f");
            RawUniform2f = Load<GlUniform2f>(gl, "glUniform2f");
            RawUniform3f = Load<GlUniform3f>(gl, "glUniform3f");
            RawUniform4f = Load<GlUniform4f>(gl, "glUniform4f");
            UniformMatrix4fv = UniformMatrix4fvRouted;
            Uniform1i = Uniform1iRouted;
            Uniform1f = Uniform1fRouted;
            Uniform2f = Uniform2fRouted;
            Uniform3f = Uniform3fRouted;
            Uniform4f = Uniform4fRouted;
            Viewport = Load<GlViewport>(gl, "glViewport");
            Scissor = Load<GlScissor>(gl, "glScissor");
            ClearColor = Load<GlClearColor>(gl, "glClearColor");
            Clear = Load<GlClear>(gl, "glClear");
            Enable = Load<GlEnable>(gl, "glEnable");
            Disable = Load<GlDisable>(gl, "glDisable");
            BlendFunc = Load<GlBlendFunc>(gl, "glBlendFunc");
            BlendFuncSeparate = TryLoad<GlBlendFuncSeparate>(gl, "glBlendFuncSeparate");
            IsBuffer = TryLoad<GlIsBuffer>(gl, "glIsBuffer");
            GetBufferParameteriv = TryLoad<GlGetBufferParameteriv>(gl, "glGetBufferParameteriv");
            DepthMask = Load<GlDepthMask>(gl, "glDepthMask");
            ColorMask = Load<GlColorMask>(gl, "glColorMask");
            DepthFunc = Load<GlDepthFunc>(gl, "glDepthFunc");
            SetCullFace = Load<GlCullFace>(gl, "glCullFace");
            RawDrawElements = Load<GlDrawElements>(gl, "glDrawElements");
            RawDrawArrays = Load<GlDrawArrays>(gl, "glDrawArrays");
            DrawElements = DrawElementsRouted;
            DrawArrays = DrawArraysRouted;
            // Instanced particle billboards: GLES 3.0 / GL 3.3 core plus the extension entry points
            // used by ANGLE's ES2 path and desktop GL's ARB_instanced_arrays contexts.
            RawDrawArraysInstanced = TryLoad<GlDrawArraysInstanced>(gl, "glDrawArraysInstanced")
                ?? TryLoad<GlDrawArraysInstanced>(gl, "glDrawArraysInstancedANGLE")
                ?? TryLoad<GlDrawArraysInstanced>(gl, "glDrawArraysInstancedARB");
            DrawArraysInstanced = RawDrawArraysInstanced is null ? null : DrawArraysInstancedRouted;
            VertexAttribDivisor = TryLoad<GlVertexAttribDivisor>(gl, "glVertexAttribDivisor")
                ?? TryLoad<GlVertexAttribDivisor>(gl, "glVertexAttribDivisorANGLE")
                ?? TryLoad<GlVertexAttribDivisor>(gl, "glVertexAttribDivisorARB");
            BindFramebuffer = Load<GlBindFramebuffer>(gl, "glBindFramebuffer");
            BlitFramebuffer = TryLoad<GlBlitFramebuffer>(gl, "glBlitFramebuffer");
            GenFramebuffers = TryLoad<GlGenFramebuffers>(gl, "glGenFramebuffers");
            DeleteFramebuffers = TryLoad<GlDeleteFramebuffers>(gl, "glDeleteFramebuffers");
            FramebufferTexture2D = TryLoad<GlFramebufferTexture2D>(gl, "glFramebufferTexture2D");
            CheckFramebufferStatus = TryLoad<GlCheckFramebufferStatus>(gl, "glCheckFramebufferStatus");
            GenTextures = Load<GlGenTextures>(gl, "glGenTextures");
            BindTexture = Load<GlBindTexture>(gl, "glBindTexture");
            TexParameteri = Load<GlTexParameteri>(gl, "glTexParameteri");
            TexParameterf = Load<GlTexParameterf>(gl, "glTexParameterf");
            TexImage2D = CountTexImage2D(Load<GlTexImage2D>(gl, "glTexImage2D"));
            TexSubImage2D = Load<GlTexSubImage2D>(gl, "glTexSubImage2D");
            GenerateMipmap = TryLoad<GlGenerateMipmap>(gl, "glGenerateMipmap");
            ActiveTexture = Load<GlActiveTexture>(gl, "glActiveTexture");
            DeleteTextures = CountDeleteTextures(Load<GlDeleteTextures>(gl, "glDeleteTextures"));
            ReadPixels = TryLoad<GlReadPixels>(gl, "glReadPixels");
            PixelStorei = TryLoad<GlPixelStorei>(gl, "glPixelStorei");
            GetString = TryLoad<GlGetString>(gl, "glGetString");
            CompressedTexImage2D = CountCompressedTexImage2D(TryLoad<GlCompressedTexImage2D>(gl, "glCompressedTexImage2D"));
            TexStorage2D = CountTexStorage2D(TryLoad<GlTexStorage2D>(gl, "glTexStorage2D"));
            CompressedTexSubImage2D = TryLoad<GlCompressedTexSubImage2D>(gl, "glCompressedTexSubImage2D");
            TexStorage3D = CountTexStorage3D(TryLoad<GlTexStorage3D>(gl, "glTexStorage3D"));
            TexSubImage3D = TryLoad<GlTexSubImage3D>(gl, "glTexSubImage3D");
            CompressedTexSubImage3D = TryLoad<GlCompressedTexSubImage3D>(gl, "glCompressedTexSubImage3D");
            GenQueries = TryLoad<GlGenQueries>(gl, "glGenQueries");
            DeleteQueries = TryLoad<GlDeleteQueries>(gl, "glDeleteQueries");
            BeginQuery = TryLoad<GlBeginQuery>(gl, "glBeginQuery");
            EndQuery = TryLoad<GlEndQuery>(gl, "glEndQuery");
            GetQueryObjectuiv = TryLoad<GlGetQueryObjectuiv>(gl, "glGetQueryObjectuiv");
            // GLES exposes timer queries through the EXT-suffixed entry points; desktop GL has the core
            // functions. Prefer EXT when present so GL_TIME_ELAPSED_EXT is legal on ANGLE.
            GenQueriesExt = TryLoad<GlGenQueries>(gl, "glGenQueriesEXT");
            DeleteQueriesExt = TryLoad<GlDeleteQueries>(gl, "glDeleteQueriesEXT");
            BeginQueryExt = TryLoad<GlBeginQuery>(gl, "glBeginQueryEXT");
            EndQueryExt = TryLoad<GlEndQuery>(gl, "glEndQueryEXT");
            GetQueryObjectuivExt = TryLoad<GlGetQueryObjectuiv>(gl, "glGetQueryObjectuivEXT");
            GetError = TryLoad<GlGetError>(gl, "glGetError");
            GetIntegerv = TryLoad<GlGetIntegerv>(gl, "glGetIntegerv");
            GetIntegervArray = TryLoad<GlGetIntegervArray>(gl, "glGetIntegerv");
            GetProgramBinary = TryLoad<GlGetProgramBinary>(gl, "glGetProgramBinary")
                ?? TryLoad<GlGetProgramBinary>(gl, "glGetProgramBinaryOES");
            ProgramBinary = TryLoad<GlProgramBinary>(gl, "glProgramBinary")
                ?? TryLoad<GlProgramBinary>(gl, "glProgramBinaryOES");
            ProgramParameteri = TryLoad<GlProgramParameteri>(gl, "glProgramParameteri");
            BindUniformLocationChromium = TryLoad<GlBindUniformLocation>(gl, "glBindUniformLocationCHROMIUM");
            PolygonOffset = TryLoad<GlPolygonOffset>(gl, "glPolygonOffset");
            RawMultiDrawElementsAngle = TryLoad<GlMultiDrawElements>(gl, "glMultiDrawElementsANGLE");
            RawMultiDrawElementsExt = TryLoad<GlMultiDrawElements>(gl, "glMultiDrawElementsEXT");
            RequestExtensionAngle = TryLoad<GlRequestExtension>(gl, "glRequestExtensionANGLE");
        }

        public GlMultiDrawElements? RawMultiDrawElementsExt { get; }

        /// <summary>GL_REQUESTABLE_EXTENSIONS_ANGLE (glGetString).</summary>
        public const uint RequestableExtensionsAngle = 0x93A8;

        public GlRequestExtension? RequestExtensionAngle { get; }

        private GlMultiDrawElements? _multiDraw;

        /// <summary>
        /// Picks the multi-draw entry point: GL_ANGLE_multi_draw (requested through GL_ANGLE_request_extension when
        /// the context lists it as requestable) or GL_EXT_multi_draw_arrays. Returns a short status for diagnostics.
        /// </summary>
        internal string ConfigureMultiDraw()
        {
            var extensions = GetExtensions() ?? string.Empty;
            if (extensions.Contains("GL_ANGLE_multi_draw", StringComparison.Ordinal) == false
                && RequestExtensionAngle is { } request
                && extensions.Contains("GL_ANGLE_request_extension", StringComparison.Ordinal))
            {
                request("GL_ANGLE_multi_draw");
                // A refused request leaves an error behind; clear it so later checks start clean.
                GetError?.Invoke();
                extensions = GetExtensions() ?? string.Empty;
            }

            if (RawMultiDrawElementsAngle is not null && extensions.Contains("GL_ANGLE_multi_draw", StringComparison.Ordinal))
            {
                _multiDraw = RawMultiDrawElementsAngle;
                MultiDrawEnabled = true;
                return "GL_ANGLE_multi_draw";
            }

            if (RawMultiDrawElementsExt is not null && extensions.Contains("GL_EXT_multi_draw_arrays", StringComparison.Ordinal))
            {
                _multiDraw = RawMultiDrawElementsExt;
                MultiDrawEnabled = true;
                return "GL_EXT_multi_draw_arrays";
            }

            _multiDraw = null;
            MultiDrawEnabled = false;
            var requestable = GetString?.Invoke(RequestableExtensionsAngle) is { } pointer && pointer != IntPtr.Zero
                ? Marshal.PtrToStringAnsi(pointer) ?? string.Empty
                : string.Empty;
            return "unavailable (looped glDrawElements; "
                + $"request_extension={extensions.Contains("GL_ANGLE_request_extension", StringComparison.Ordinal)}, "
                + $"requestable={requestable.Contains("GL_ANGLE_multi_draw", StringComparison.Ordinal)}, "
                + $"entry={RawMultiDrawElementsAngle is not null}, "
                + $"ext_multi_draw_arrays={extensions.Contains("GL_EXT_multi_draw_arrays", StringComparison.Ordinal)})";
        }

        /// <summary>
        /// Set by the renderer once GL_ANGLE_multi_draw is in the extension string (the entry point alone does
        /// not prove the extension is enabled for this context).
        /// </summary>
        internal bool MultiDrawEnabled { get; set; }

        public GlMultiDrawElements? RawMultiDrawElementsAngle { get; }

        /// <summary>
        /// Submits several index ranges with identical state in one call. ANGLE's front end validates and syncs
        /// state once and then loops the backend draws, which is far cheaper than the same number of
        /// glDrawElements calls. Falls back to a loop when the extension is missing.
        /// </summary>
        public void MultiDrawElements(uint mode, int[] counts, uint type, IntPtr[] offsets, int drawCount)
        {
            if (drawCount <= 0)
            {
                return;
            }

            if (VariantGroup is { Bound: true } group)
            {
                group.PrepareDraw(drawCount);
            }

            if (WireframeScope && mode == Triangles && type == UnsignedInt && TryMultiDrawWireframe(counts, offsets, drawCount))
            {
                return;
            }

            if (MultiDrawEnabled && _multiDraw is { } multi && drawCount > 1)
            {
                multi(mode, counts, type, offsets, drawCount);
                return;
            }

            for (var index = 0; index < drawCount; index++)
            {
                RawDrawElements(mode, counts[index], type, offsets[index]);
            }
        }

        // Shader variants (WorldShaderVariants): when a variant group is installed, program, uniform and draw
        // calls route through it so that one logical program can be served by several linked variants that
        // share uniform locations. Without a group every call goes straight to the driver.
        internal GlProgramVariantGroup? VariantGroup { get; set; }

        public GlUseProgram RawUseProgram { get; }
        public GlUniformMatrix4fv RawUniformMatrix4fv { get; }
        public GlUniform1i RawUniform1i { get; }
        public GlUniform1f RawUniform1f { get; }
        public GlUniform2f RawUniform2f { get; }
        public GlUniform3f RawUniform3f { get; }
        public GlUniform4f RawUniform4f { get; }
        public GlDrawElements RawDrawElements { get; }
        public GlDrawArrays RawDrawArrays { get; }
        public GlDrawArraysInstanced? RawDrawArraysInstanced { get; }
        public GlBindUniformLocation? BindUniformLocationChromium { get; }

        private void UseProgramRouted(uint program)
        {
            if (VariantGroup is { } group)
            {
                group.UseProgram(program);
                return;
            }

            RawUseProgram(program);
        }

        private void UniformMatrix4fvRouted(int location, int count, bool transpose, float[] value)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.UniformMatrix4(location, transpose, value);
                return;
            }

            RawUniformMatrix4fv(location, count, transpose, value);
        }

        private void Uniform1iRouted(int location, int value)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.Uniform1i(location, value);
                return;
            }

            RawUniform1i(location, value);
        }

        private void Uniform1fRouted(int location, float value)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.UniformFloat(location, 1, value, 0f, 0f, 0f);
                return;
            }

            RawUniform1f(location, value);
        }

        private void Uniform2fRouted(int location, float first, float second)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.UniformFloat(location, 2, first, second, 0f, 0f);
                return;
            }

            RawUniform2f(location, first, second);
        }

        private void Uniform3fRouted(int location, float first, float second, float third)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.UniformFloat(location, 3, first, second, third, 0f);
                return;
            }

            RawUniform3f(location, first, second, third);
        }

        private void Uniform4fRouted(int location, float first, float second, float third, float fourth)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.UniformFloat(location, 4, first, second, third, fourth);
                return;
            }

            RawUniform4f(location, first, second, third, fourth);
        }

        private void DrawElementsRouted(uint mode, int count, uint type, IntPtr indices)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.PrepareDraw();
            }

            if (WireframeScope && mode == Triangles && type == UnsignedInt && TryDrawWireframe(count, indices))
            {
                return;
            }

            RawDrawElements(mode, count, type, indices);
        }

        private void DrawArraysRouted(uint mode, int first, int count)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.PrepareDraw();
            }

            RawDrawArrays(mode, first, count);
        }

        private void DrawArraysInstancedRouted(uint mode, int first, int count, int instanceCount)
        {
            if (VariantGroup is { Bound: true } group)
            {
                group.PrepareDraw();
            }

            RawDrawArraysInstanced!(mode, first, count, instanceCount);
        }

        public GlGenVertexArrays GenVertexArrays { get; }
        public GlBindVertexArray BindVertexArray { get; }
        public GlDeleteVertexArrays DeleteVertexArrays { get; }
        public GlGenBuffers GenBuffers { get; }
        public GlBindBuffer BindBuffer { get; }
        public GlBufferData BufferData { get; }
        public GlBufferSubData BufferSubData { get; }
        public GlDeleteBuffers DeleteBuffers { get; }
        public GlCopyBufferSubData? CopyBufferSubData { get; }
        public GlMapBufferRange? MapBufferRange { get; }
        public GlUnmapBuffer? UnmapBuffer { get; }
        public GlFenceSync? FenceSync { get; }
        public GlClientWaitSync? ClientWaitSync { get; }
        public GlDeleteSync? DeleteSync { get; }
        /// <summary>glFinish: diagnostics only (texture-write benchmark), never on the frame path.</summary>
        public GlFinish? Finish { get; }
        public GlEnableVertexAttribArray EnableVertexAttribArray { get; }
        public GlEnableVertexAttribArray DisableVertexAttribArray { get; }
        public GlVertexAttribPointer VertexAttribPointer { get; }
        public GlCreateShader CreateShader { get; }
        public GlShaderSource ShaderSource { get; }
        public GlCompileShader CompileShader { get; }
        public GlGetShaderiv GetShaderiv { get; }
        public GlGetShaderInfoLog GetShaderInfoLog { get; }
        public GlDeleteShader DeleteShader { get; }
        public GlCreateProgram CreateProgram { get; }
        public GlAttachShader AttachShader { get; }
        public GlBindAttribLocation BindAttribLocation { get; }
        public GlLinkProgram LinkProgram { get; }
        public GlGetProgramiv GetProgramiv { get; }
        public GlGetProgramInfoLog GetProgramInfoLog { get; }
        public GlDeleteProgram DeleteProgram { get; }
        public GlUseProgram UseProgram { get; }
        public GlGetUniformLocation RawGetUniformLocation { get; }

        /// <summary>For the world program the location every variant of it has.</summary>
        public GlGetUniformLocation GetUniformLocation { get; }
        public GlUniformMatrix4fv UniformMatrix4fv { get; }
        public GlUniform1i Uniform1i { get; }
        public GlUniform1f Uniform1f { get; }
        public GlUniform2f Uniform2f { get; }
        public GlUniform3f Uniform3f { get; }
        public GlUniform4f Uniform4f { get; }
        public GlViewport Viewport { get; }
        public GlScissor Scissor { get; }
        public GlClearColor ClearColor { get; }
        public GlClear Clear { get; }
        public GlEnable Enable { get; }
        public GlDisable Disable { get; }
        public GlBlendFunc BlendFunc { get; }
        public GlBlendFuncSeparate? BlendFuncSeparate { get; }

        /// <summary>Diagnostics only (GL buffer census).</summary>
        public GlIsBuffer? IsBuffer { get; }

        /// <summary>Diagnostics only (GL buffer census).</summary>
        public GlGetBufferParameteriv? GetBufferParameteriv { get; }
        public GlDepthMask DepthMask { get; }
        public GlColorMask ColorMask { get; }
        public GlPolygonOffset? PolygonOffset { get; }
        public GlDepthFunc DepthFunc { get; }
        public GlCullFace SetCullFace { get; }
        public GlDrawElements DrawElements { get; }
        public GlDrawArrays DrawArrays { get; }
        public GlDrawArraysInstanced? DrawArraysInstanced { get; }
        public GlVertexAttribDivisor? VertexAttribDivisor { get; }
        public GlBindFramebuffer BindFramebuffer { get; }
        public GlBlitFramebuffer? BlitFramebuffer { get; }
        public GlGenFramebuffers? GenFramebuffers { get; }
        public GlDeleteFramebuffers? DeleteFramebuffers { get; }
        public GlFramebufferTexture2D? FramebufferTexture2D { get; }
        public GlCheckFramebufferStatus? CheckFramebufferStatus { get; }
        public bool SupportsProbeCapture => GenFramebuffers is not null && DeleteFramebuffers is not null
            && FramebufferTexture2D is not null && CheckFramebufferStatus is not null;
        public GlGenTextures GenTextures { get; }
        public GlBindTexture BindTexture { get; }
        public GlTexParameteri TexParameteri { get; }
        public GlTexParameterf TexParameterf { get; }
        public GlTexImage2D TexImage2D { get; }
        public GlTexSubImage2D TexSubImage2D { get; }
        public GlGenerateMipmap? GenerateMipmap { get; }
        public GlActiveTexture ActiveTexture { get; }
        public GlDeleteTextures DeleteTextures { get; }
        public GlReadPixels? ReadPixels { get; }
        public GlPixelStorei? PixelStorei { get; }
        public GlGetString? GetString { get; }
        public GlCompressedTexImage2D? CompressedTexImage2D { get; }

        /// <summary>glTexStorage2D (ES 3.0 / GL 4.2); only used when the renderer enables immutable storage.</summary>
        public GlTexStorage2D? TexStorage2D { get; }

        public GlCompressedTexSubImage2D? CompressedTexSubImage2D { get; }

        /// <summary>glTexStorage3D (ES 3.0): immutable storage for the base-colour texture array pages.</summary>
        public GlTexStorage3D? TexStorage3D { get; }

        /// <summary>glTexSubImage3D (ES 3.0): fills the array of average colours.</summary>
        public GlTexSubImage3D? TexSubImage3D { get; }

        /// <summary>glCompressedTexSubImage3D (ES 3.0): writes one mip level of one texture array layer.</summary>
        public GlCompressedTexSubImage3D? CompressedTexSubImage3D { get; }
        public GlGenQueries? GenQueries { get; }
        public GlDeleteQueries? DeleteQueries { get; }
        public GlBeginQuery? BeginQuery { get; }
        public GlEndQuery? EndQuery { get; }
        public GlGetQueryObjectuiv? GetQueryObjectuiv { get; }
        public GlGenQueries? GenQueriesExt { get; }
        public GlDeleteQueries? DeleteQueriesExt { get; }
        public GlBeginQuery? BeginQueryExt { get; }
        public GlEndQuery? EndQueryExt { get; }
        public GlGetQueryObjectuiv? GetQueryObjectuivExt { get; }
        public GlGetError? GetError { get; }
        public GlGetIntegerv? GetIntegerv { get; }
        /// <summary>glGetIntegerv for multi-value state (viewport, colour write mask); the array must hold every value.</summary>
        public GlGetIntegervArray? GetIntegervArray { get; }
        public GlGetProgramBinary? GetProgramBinary { get; }
        public GlProgramBinary? ProgramBinary { get; }
        public GlProgramParameteri? ProgramParameteri { get; }

        /// <summary>Timer-query entry points, preferring the EXT variants used by GLES/ANGLE.</summary>
        public GlGenQueries? QueryGen => GenQueriesExt ?? GenQueries;
        public GlDeleteQueries? QueryDelete => DeleteQueriesExt ?? DeleteQueries;
        public GlBeginQuery? QueryBegin => BeginQueryExt ?? BeginQuery;
        public GlEndQuery? QueryEnd => EndQueryExt ?? EndQuery;
        public GlGetQueryObjectuiv? QueryResultRead => GetQueryObjectuivExt ?? GetQueryObjectuiv;

        /// <summary>The GL_VERSION string, or null when the context does not expose glGetString.</summary>
        public string? GetVersion() => ReadString(Version);

        /// <summary>The GL_EXTENSIONS string, or null when the context does not expose glGetString.</summary>
        public string? GetExtensions() => ReadString(Extensions);

        private string? ReadString(uint name)
        {
            if (GetString is null)
            {
                return null;
            }

            var pointer = GetString(name);
            return pointer == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(pointer);
        }

        private static T Load<T>(GlInterface gl, string name) where T : Delegate
        {
            var address = gl.GetProcAddress(name);
            if (address == IntPtr.Zero)
            {
                throw new NotSupportedException($"The OpenGL context does not provide {name}.");
            }

            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        private static T? TryLoad<T>(GlInterface gl, string name) where T : Delegate
        {
            var address = gl.GetProcAddress(name);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenVertexArrays(int count, out uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindVertexArray(uint array);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteVertexArrays(int count, ref uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenBuffers(int count, out uint buffers);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindBuffer(uint target, uint buffer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBufferData(uint target, IntPtr size, IntPtr data, uint usage);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBufferSubData(uint target, IntPtr offset, IntPtr size, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteBuffers(int count, ref uint buffers);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCopyBufferSubData(uint readTarget, uint writeTarget, IntPtr readOffset, IntPtr writeOffset, IntPtr size);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr GlMapBufferRange(uint target, IntPtr offset, IntPtr length, uint access);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr GlFenceSync(uint condition, uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate uint GlClientWaitSync(IntPtr sync, uint flags, ulong timeout);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteSync(IntPtr sync);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate byte GlUnmapBuffer(uint target);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlFinish();
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlEnableVertexAttribArray(uint index);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlVertexAttribPointer(uint index, int size, uint type, bool normalized, int stride, IntPtr pointer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate uint GlCreateShader(uint shaderType);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate void GlShaderSource(uint shader, int count, string[] source, int[] length);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCompileShader(uint shader);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetShaderiv(uint shader, uint parameter, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate void GlGetShaderInfoLog(uint shader, int maximumLength, out int length, System.Text.StringBuilder infoLog);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteShader(uint shader);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate uint GlCreateProgram();
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlAttachShader(uint program, uint shader);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate void GlBindAttribLocation(uint program, uint index, string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlLinkProgram(uint program);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetProgramiv(uint program, uint parameter, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate void GlGetProgramInfoLog(uint program, int maximumLength, out int length, System.Text.StringBuilder infoLog);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteProgram(uint program);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUseProgram(uint program);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindUniformLocation(uint program, int location, [MarshalAs(UnmanagedType.LPStr)] string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate int GlGetUniformLocation(uint program, string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniformMatrix4fv(int location, int count, bool transpose, float[] value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform1i(int location, int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform1f(int location, float value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform2f(int location, float first, float second);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform3f(int location, float first, float second, float third);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform4f(int location, float first, float second, float third, float fourth);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlViewport(int x, int y, int width, int height);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlScissor(int x, int y, int width, int height);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlClearColor(float red, float green, float blue, float alpha);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlClear(uint mask);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlEnable(uint capability);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDisable(uint capability);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBlendFunc(uint source, uint destination);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate byte GlIsBuffer(uint buffer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetBufferParameteriv(uint target, uint parameter, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBlendFuncSeparate(uint sourceRgb, uint destinationRgb, uint sourceAlpha, uint destinationAlpha);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDepthMask(bool enabled);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlPolygonOffset(float factor, float units);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlColorMask(bool red, bool green, bool blue, bool alpha);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDepthFunc(uint function);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCullFace(uint mode);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDrawElements(uint mode, int count, uint type, IntPtr indices);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlRequestExtension([MarshalAs(UnmanagedType.LPStr)] string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlMultiDrawElements(uint mode, int[] counts, uint type, IntPtr[] indices, int drawCount);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDrawArrays(uint mode, int first, int count);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDrawArraysInstanced(uint mode, int first, int count, int instanceCount);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlVertexAttribDivisor(uint index, uint divisor);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindFramebuffer(uint target, uint framebuffer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBlitFramebuffer(int srcX0, int srcY0, int srcX1, int srcY1, int dstX0, int dstY0, int dstX1, int dstY1, uint mask, uint filter);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenFramebuffers(int count, out uint framebuffers);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteFramebuffers(int count, ref uint framebuffers);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlFramebufferTexture2D(uint target, uint attachment, uint textarget, uint texture, int level);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate uint GlCheckFramebufferStatus(uint target);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenTextures(int count, out uint textures);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindTexture(uint target, uint texture);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexParameteri(uint target, uint parameter, int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexParameterf(uint target, uint parameter, float value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexImage2D(uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexSubImage2D(uint target, int level, int xOffset, int yOffset, int width, int height, uint format, uint type, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenerateMipmap(uint target);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlActiveTexture(uint texture);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteTextures(int count, ref uint textures);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlReadPixels(int x, int y, int width, int height, uint format, uint type, IntPtr pixels);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlPixelStorei(uint parameter, int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr GlGetString(uint name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexStorage2D(uint target, int levels, int internalFormat, int width, int height);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCompressedTexSubImage2D(uint target, int level, int xOffset, int yOffset, int width, int height, int format, int imageSize, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexStorage3D(uint target, int levels, int internalFormat, int width, int height, int depth);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexSubImage3D(uint target, int level, int xOffset, int yOffset, int zOffset, int width, int height, int depth, uint format, uint type, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCompressedTexSubImage3D(uint target, int level, int xOffset, int yOffset, int zOffset, int width, int height, int depth, int format, int imageSize, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCompressedTexImage2D(uint target, int level, int internalFormat, int width, int height, int border, int imageSize, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenQueries(int count, out uint queries);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteQueries(int count, ref uint queries);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBeginQuery(uint target, uint query);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlEndQuery(uint target);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetQueryObjectuiv(uint query, uint parameter, out uint value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate uint GlGetError();
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetIntegerv(uint name, out int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetIntegervArray(uint name, [Out] int[] values);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGetProgramBinary(uint program, int bufferSize, out int length, out uint binaryFormat, IntPtr binary);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlProgramBinary(uint program, uint binaryFormat, IntPtr binary, int length);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlProgramParameteri(uint program, uint parameter, int value);
    }
}

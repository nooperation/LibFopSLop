using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace LibFopSLop.Avalonia.Controls
{
    internal sealed class OpenGlApi
    {
        public const uint ArrayBuffer = 0x8892;
        public const uint ElementArrayBuffer = 0x8893;
        public const uint StaticDraw = 0x88E4;
        public const uint Float = 0x1406;
        public const uint UnsignedInt = 0x1405;
        public const uint Triangles = 0x0004;
        public const uint VertexShader = 0x8B31;
        public const uint FragmentShader = 0x8B30;
        public const uint CompileStatus = 0x8B81;
        public const uint LinkStatus = 0x8B82;
        public const uint ColorBufferBit = 0x00004000;
        public const uint DepthBufferBit = 0x00000100;
        public const uint DepthTest = 0x0B71;
        public const uint LessOrEqual = 0x0203;
        public const uint CullFaceCapability = 0x0B44;
        public const uint Back = 0x0405;
        public const uint Framebuffer = 0x8D40;
        public const uint Texture2D = 0x0DE1;
        public const uint TextureMinFilter = 0x2801;
        public const uint TextureMagFilter = 0x2800;
        public const int Nearest = 0x2600;
        public const int Linear = 0x2601;
        public const int Rgba = 0x1908;
        public const uint UnsignedByte = 0x1401;
        public const uint Texture0 = 0x84C0;
        public const uint Blend = 0x0BE2;
        public const uint SourceAlpha = 0x0302;
        public const uint OneMinusSourceAlpha = 0x0303;

        public OpenGlApi(GlInterface gl)
        {
            GenVertexArrays = Load<GlGenVertexArrays>(gl, "glGenVertexArrays");
            BindVertexArray = Load<GlBindVertexArray>(gl, "glBindVertexArray");
            DeleteVertexArrays = Load<GlDeleteVertexArrays>(gl, "glDeleteVertexArrays");
            GenBuffers = Load<GlGenBuffers>(gl, "glGenBuffers");
            BindBuffer = Load<GlBindBuffer>(gl, "glBindBuffer");
            BufferData = Load<GlBufferData>(gl, "glBufferData");
            DeleteBuffers = Load<GlDeleteBuffers>(gl, "glDeleteBuffers");
            EnableVertexAttribArray = Load<GlEnableVertexAttribArray>(gl, "glEnableVertexAttribArray");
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
            UseProgram = Load<GlUseProgram>(gl, "glUseProgram");
            GetUniformLocation = Load<GlGetUniformLocation>(gl, "glGetUniformLocation");
            UniformMatrix4fv = Load<GlUniformMatrix4fv>(gl, "glUniformMatrix4fv");
            Uniform1i = Load<GlUniform1i>(gl, "glUniform1i");
            Uniform1f = Load<GlUniform1f>(gl, "glUniform1f");
            Uniform2f = Load<GlUniform2f>(gl, "glUniform2f");
            Uniform3f = Load<GlUniform3f>(gl, "glUniform3f");
            Uniform4f = Load<GlUniform4f>(gl, "glUniform4f");
            Viewport = Load<GlViewport>(gl, "glViewport");
            ClearColor = Load<GlClearColor>(gl, "glClearColor");
            Clear = Load<GlClear>(gl, "glClear");
            Enable = Load<GlEnable>(gl, "glEnable");
            Disable = Load<GlDisable>(gl, "glDisable");
            BlendFunc = Load<GlBlendFunc>(gl, "glBlendFunc");
            DepthMask = Load<GlDepthMask>(gl, "glDepthMask");
            DepthFunc = Load<GlDepthFunc>(gl, "glDepthFunc");
            SetCullFace = Load<GlCullFace>(gl, "glCullFace");
            DrawElements = Load<GlDrawElements>(gl, "glDrawElements");
            BindFramebuffer = Load<GlBindFramebuffer>(gl, "glBindFramebuffer");
            GenTextures = Load<GlGenTextures>(gl, "glGenTextures");
            BindTexture = Load<GlBindTexture>(gl, "glBindTexture");
            TexParameteri = Load<GlTexParameteri>(gl, "glTexParameteri");
            TexImage2D = Load<GlTexImage2D>(gl, "glTexImage2D");
            ActiveTexture = Load<GlActiveTexture>(gl, "glActiveTexture");
            DeleteTextures = Load<GlDeleteTextures>(gl, "glDeleteTextures");
        }

        public GlGenVertexArrays GenVertexArrays { get; }
        public GlBindVertexArray BindVertexArray { get; }
        public GlDeleteVertexArrays DeleteVertexArrays { get; }
        public GlGenBuffers GenBuffers { get; }
        public GlBindBuffer BindBuffer { get; }
        public GlBufferData BufferData { get; }
        public GlDeleteBuffers DeleteBuffers { get; }
        public GlEnableVertexAttribArray EnableVertexAttribArray { get; }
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
        public GlGetUniformLocation GetUniformLocation { get; }
        public GlUniformMatrix4fv UniformMatrix4fv { get; }
        public GlUniform1i Uniform1i { get; }
        public GlUniform1f Uniform1f { get; }
        public GlUniform2f Uniform2f { get; }
        public GlUniform3f Uniform3f { get; }
        public GlUniform4f Uniform4f { get; }
        public GlViewport Viewport { get; }
        public GlClearColor ClearColor { get; }
        public GlClear Clear { get; }
        public GlEnable Enable { get; }
        public GlDisable Disable { get; }
        public GlBlendFunc BlendFunc { get; }
        public GlDepthMask DepthMask { get; }
        public GlDepthFunc DepthFunc { get; }
        public GlCullFace SetCullFace { get; }
        public GlDrawElements DrawElements { get; }
        public GlBindFramebuffer BindFramebuffer { get; }
        public GlGenTextures GenTextures { get; }
        public GlBindTexture BindTexture { get; }
        public GlTexParameteri TexParameteri { get; }
        public GlTexImage2D TexImage2D { get; }
        public GlActiveTexture ActiveTexture { get; }
        public GlDeleteTextures DeleteTextures { get; }

        private static T Load<T>(GlInterface gl, string name) where T : Delegate
        {
            var address = gl.GetProcAddress(name);
            if (address == IntPtr.Zero)
            {
                throw new NotSupportedException($"The OpenGL context does not provide {name}.");
            }

            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenVertexArrays(int count, out uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindVertexArray(uint array);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteVertexArrays(int count, ref uint arrays);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenBuffers(int count, out uint buffers);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindBuffer(uint target, uint buffer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBufferData(uint target, IntPtr size, IntPtr data, uint usage);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteBuffers(int count, ref uint buffers);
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
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate int GlGetUniformLocation(uint program, string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniformMatrix4fv(int location, int count, bool transpose, float[] value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform1i(int location, int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform1f(int location, float value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform2f(int location, float first, float second);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform3f(int location, float first, float second, float third);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlUniform4f(int location, float first, float second, float third, float fourth);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlViewport(int x, int y, int width, int height);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlClearColor(float red, float green, float blue, float alpha);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlClear(uint mask);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlEnable(uint capability);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDisable(uint capability);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBlendFunc(uint source, uint destination);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDepthMask(bool enabled);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDepthFunc(uint function);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlCullFace(uint mode);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDrawElements(uint mode, int count, uint type, IntPtr indices);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindFramebuffer(uint target, uint framebuffer);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlGenTextures(int count, out uint textures);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlBindTexture(uint target, uint texture);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexParameteri(uint target, uint parameter, int value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlTexImage2D(uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlActiveTexture(uint texture);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void GlDeleteTextures(int count, ref uint textures);
    }
}

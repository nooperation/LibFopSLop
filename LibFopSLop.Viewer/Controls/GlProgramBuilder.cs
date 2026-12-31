using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.OpenGL;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Controls
{
    /// <summary>
    /// Builds programs on a thread with a graphics context of its own, for drivers that cannot do it in the background
    /// themselves (phones have no KHR_parallel_shader_compile). The context shares its objects with the one that draws, so a program can be
    /// used there as it is.
    /// </summary>
    internal sealed class GlProgramBuilder : IDisposable
    {
        /// <summary>Shader compilers recurse deeply; other threads of ours have less.</summary>
        private const int StackBytes = 8 * 1024 * 1024;

        private readonly IGlContext _context;
        private readonly BlockingCollection<Job> _jobs = [];
        private OpenGlApi? _api;

        private GlProgramBuilder(IGlContext context)
        {
            _context = context;
        }

        /// <summary>A/B switch; applies to the next view that is opened.</summary>
        public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("LIBFOPSLOP_SHADER_BUILDER") != "0";

        /// <summary>A program on its way.</summary>
        /// <param name="Work">Makes it, on the builder's thread.</param>
        internal sealed record Job(Func<OpenGlApi, uint> Work)
        {
            private readonly TaskCompletionSource<uint?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool IsDone => _result.Task.IsCompleted;

            /// <summary>Once done: the program, or null when the builder could not work at all.</summary>
            public uint? Program => _result.Task.Result;

            public double Milliseconds { get; private set; }

            public void Run(OpenGlApi api)
            {
                var started = Stopwatch.GetTimestamp();
                var program = Work(api);
                Milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                _result.TrySetResult(program);
            }

            public void GiveUp() => _result.TrySetResult(null);
        }

        /// <summary>Null where contexts cannot share. On the thread that draws, with <paramref name="drawing"/> current.</summary>
        public static GlProgramBuilder? TryStart(IGlContext? drawing)
        {
            if (Enabled == false || drawing is not { CanCreateSharedContext: true })
            {
                return null;
            }

            try
            {
                if (drawing.CreateSharedContext([drawing.Version]) is not { } context)
                {
                    return null;
                }

                var builder = new GlProgramBuilder(context);
                new Thread(builder.Run, StackBytes) { IsBackground = true, Name = "Shader builder", Priority = ThreadPriority.BelowNormal }.Start();
                return builder;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                DiagnosticsHub.Record("renderer", "No context to build shaders in.", new { message = exception.Message });
                return null;
            }
        }

        public Job Start(Func<OpenGlApi, uint> work)
        {
            var job = new Job(work);
            try
            {
                _jobs.Add(job);
            }
            catch (InvalidOperationException)
            {
                // The thread has ended
                job.GiveUp();
            }

            return job;
        }

        /// <summary>Ends the thread after the program it is at. What nobody took goes with the two contexts.</summary>
        public void Dispose() => _jobs.CompleteAdding();

        private void Run()
        {
            try
            {
                foreach (var job in _jobs.GetConsumingEnumerable())
                {
                    if (_jobs.IsAddingCompleted)
                    {
                        job.GiveUp();
                        continue;
                    }

                    try
                    {
                        using (_context.MakeCurrent())
                        {
                            _api ??= new OpenGlApi(_context.GlInterface);
                            job.Run(_api);
                        }
                    }
                    finally
                    {
                        job.GiveUp();
                    }
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                DiagnosticsHub.Record("renderer", "The shader builder stopped.", new { type = exception.GetType().Name, message = exception.Message });
            }
            finally
            {
                _jobs.CompleteAdding();
                while (_jobs.TryTake(out var left))
                {
                    left.GiveUp();
                }

                try
                {
                    _context.Dispose();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // Lost together with the graphics card
                }
            }
        }
    }
}

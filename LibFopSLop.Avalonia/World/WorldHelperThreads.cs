using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// Persistent background threads for fork/join builder work whose helpers block on the world work budget (which
    /// must not tie up thread-pool threads). Helpers park between batches, so a build no longer pays a thread start
    /// per helper (avatar overlay builds started up to three threads each, ~2% of a core while a region streamed).
    /// Concurrent batches take separate helpers; the set only grows when every parked helper is busy.
    /// </summary>
    internal static class WorldHelperThreads
    {
        private sealed class Helper
        {
            public readonly SemaphoreSlim Signal = new(0);
            public Action? Work;
            public Batch? Batch;
        }

        /// <summary>A dispatched batch; <see cref="Wait"/> returns once every helper finished its work.</summary>
        public sealed class Batch
        {
            private readonly CountdownEvent _remaining;

            internal Batch(int helpers)
            {
                _remaining = new CountdownEvent(Math.Max(1, helpers));
                if (helpers == 0)
                {
                    _remaining.Signal();
                }
            }

            internal void Complete() => _remaining.Signal();

            public void Wait()
            {
                _remaining.Wait();
                _remaining.Dispose();
            }
        }

        private static readonly object s_gate = new();
        private static readonly Stack<Helper> s_idle = new();
        private static int s_created;

        /// <summary>Helper threads created so far (diagnostics and tests).</summary>
        public static int Created => Volatile.Read(ref s_created);

        /// <summary>
        /// Runs <paramref name="work"/> once on each of <paramref name="helpers"/> background helpers. The caller
        /// does its own share and then calls <see cref="Batch.Wait"/>. Exceptions must be handled inside the work.
        /// </summary>
        public static Batch Start(int helpers, Action work)
        {
            ArgumentNullException.ThrowIfNull(work);
            var batch = new Batch(helpers);
            for (var index = 0; index < helpers; index++)
            {
                Helper? helper = null;
                lock (s_gate)
                {
                    s_idle.TryPop(out helper);
                }

                helper ??= CreateHelper();
                helper.Work = work;
                helper.Batch = batch;
                helper.Signal.Release();
            }

            return batch;
        }

        private static Helper CreateHelper()
        {
            var helper = new Helper();
            var index = Interlocked.Increment(ref s_created);
            var thread = new Thread(() => HelperLoop(helper))
            {
                Name = "World helper " + index,
                IsBackground = true,
            };
            thread.Start();
            return helper;
        }

        private static void HelperLoop(Helper helper)
        {
            while (true)
            {
                helper.Signal.Wait();
                RunOnce(helper);
            }
        }

        // A method of its own: in the loop, which never ends, the last work stays in a local variable while the helper is
        // idle, and with it the whole scene and avatar build it was for. The least used helper kept them for hours.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunOnce(Helper helper)
        {
            LibFopSLop.Avalonia.Services.FrameThreadPolicy.ApplyToWorkerThread();
            var work = helper.Work;
            var batch = helper.Batch;
            helper.Work = null;
            helper.Batch = null;
            try
            {
                work?.Invoke();
            }
            catch (Exception exception)
            {
                LibFopSLop.Avalonia.Services.DiagnosticsHub.Record("renderer", "World helper work failed.", new
                {
                    type = exception.GetType().Name,
                    message = exception.Message,
                });
            }
            finally
            {
                // Park before signalling, so the caller's next batch finds this helper idle.
                lock (s_gate)
                {
                    s_idle.Push(helper);
                }

                batch?.Complete();
            }
        }
    }
}

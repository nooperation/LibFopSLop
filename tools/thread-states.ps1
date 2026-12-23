#requires -Version 5.1
<#
.SYNOPSIS
  What one thread of a running viewer is doing while a frame is late: running, runnable but not scheduled, or
  waiting, and which other threads held the processors meanwhile.

.DESCRIPTION
  A stage timer says that a call took 80 ms; it cannot say whether the thread computed, was preempted or slept
  in a wait inside it, and the managed sample profiler shows nothing of native calls. This samples the
  scheduler state of every thread of the process as fast as the system hands it out (100-200 times a second)
  and reports, for the watched thread (the UI thread, which renders the world, unless -ThreadId is given):

  - its share of samples running, ready (runnable, no processor: preempted or starved) and waiting by reason
    (UserRequest is a wait the code asked for: a lock, an event, a driver call that blocks; Executive and the
    others are kernel waits);
  - the stretches of -MinStretchMs or more in which it never ran, by what it was doing instead, with their
    summed time: these are the late frames;
  - the processor time of the other threads over the window and during those stretches, by name and base
    priority at the time of the sample (a pool thread changes priority per work item).

  Windows only (thread descriptions and start addresses come from kernel32 and ntdll). Run it from a second
  shell or a job while the viewer does what is being measured.

.PARAMETER ViewerPid
  Process id; the first LibFopSLop.Avalonia process when omitted.

.PARAMETER ThreadId
  Thread to watch; the process's oldest thread (the UI thread) when omitted.

.PARAMETER Seconds
  Length of the window (default 15).

.PARAMETER ByThread
  List the other threads' processor time per thread id (#id, decimal) instead of summed by name, to look a
  thread up in a trace (`tools/tracewalk -- threads`).

.PARAMETER MinStretchMs
  Shortest stretch without the thread running that is reported (default 30).

.EXAMPLE
  tools/thread-states.ps1 -Seconds 17
#>
param([int]$ViewerPid = 0, [int]$ThreadId = 0, [int]$Seconds = 15, [int]$MinStretchMs = 30, [int]$Top = 10, [switch]$ByThread)
$ErrorActionPreference = 'Stop'
if ($ViewerPid -eq 0) { $ViewerPid = (Get-Process LibFopSLop.Avalonia | Select-Object -First 1).Id }
if (-not ('LibFopSLopThreadStates' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
public static class LibFopSLopThreadStates
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern int GetThreadDescription(IntPtr thread, out IntPtr description);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr thread, int infoClass, out IntPtr value, int length, IntPtr returned);

    public sealed class Sample
    {
        public double Ms;
        public string State;
        public int Priority;
        public int[] Running;
        public int[] Ready;
    }

    public static long StartAddress(int threadId)
    {
        var handle = OpenThread(0x0040, false, (uint)threadId);
        if (handle == IntPtr.Zero) { return 0; }
        try
        {
            IntPtr value;
            return NtQueryInformationThread(handle, 9, out value, IntPtr.Size, IntPtr.Zero) == 0 ? value.ToInt64() : 0;
        }
        finally { CloseHandle(handle); }
    }

    public static string Describe(int threadId)
    {
        var handle = OpenThread(0x0800, false, (uint)threadId);
        if (handle == IntPtr.Zero) { return ""; }
        try
        {
            IntPtr text;
            if (GetThreadDescription(handle, out text) < 0 || text == IntPtr.Zero) { return ""; }
            var value = Marshal.PtrToStringUni(text);
            LocalFree(text);
            return value ?? "";
        }
        finally { CloseHandle(handle); }
    }

    public static int OldestThread(int processId)
    {
        using (var process = Process.GetProcessById(processId))
        {
            var oldest = 0;
            var started = DateTime.MaxValue;
            foreach (ProcessThread thread in process.Threads)
            {
                try
                {
                    if (thread.StartTime < started) { started = thread.StartTime; oldest = thread.Id; }
                }
                catch (Exception) { }
            }

            return oldest;
        }
    }

    public static List<Sample> Run(int processId, int threadId, int seconds)
    {
        var samples = new List<Sample>(seconds * 250);
        var running = new List<int>();
        var ready = new List<int>();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            using (var process = Process.GetProcessById(processId))
            {
                var sample = new Sample { Ms = clock.Elapsed.TotalMilliseconds, State = "gone" };
                running.Clear();
                ready.Clear();
                foreach (ProcessThread thread in process.Threads)
                {
                    var state = thread.ThreadState;
                    if (thread.Id == threadId)
                    {
                        sample.Priority = thread.BasePriority;
                        sample.State = state == System.Diagnostics.ThreadState.Running ? "running"
                            : state == System.Diagnostics.ThreadState.Ready || state == System.Diagnostics.ThreadState.Standby ? "ready"
                            : state == System.Diagnostics.ThreadState.Wait ? "wait " + thread.WaitReason
                            : state.ToString();
                    }
                    else if (state == System.Diagnostics.ThreadState.Running)
                    {
                        // Pool threads change priority per work item, so the base priority is taken with the
                        // sample (kernel levels in a normal-class process: 8 normal, 7 below normal, 6 lowest,
                        // 10 highest, 15 time critical).
                        running.Add(thread.Id);
                        running.Add(thread.BasePriority);
                    }
                    else if (state == System.Diagnostics.ThreadState.Ready || state == System.Diagnostics.ThreadState.Standby)
                    {
                        ready.Add(thread.Id);
                    }
                }

                sample.Running = running.ToArray();
                sample.Ready = ready.ToArray();
                samples.Add(sample);
            }
        }

        return samples;
    }
}
'@
}

if ($ThreadId -eq 0) { $ThreadId = [LibFopSLopThreadStates]::OldestThread($ViewerPid) }
$samples = [LibFopSLopThreadStates]::Run($ViewerPid, $ThreadId, $Seconds)
$modules = (Get-Process -Id $ViewerPid).Modules | ForEach-Object {
    [pscustomobject]@{ Name = $_.ModuleName; Start = $_.BaseAddress.ToInt64(); End = $_.BaseAddress.ToInt64() + $_.ModuleMemorySize }
}
$names = @{}
function Get-ThreadName([int]$id) {
    if ($names.ContainsKey($id)) { return $names[$id] }
    $name = [LibFopSLopThreadStates]::Describe($id)
    if (-not $name -or $name -match '^0x') {
        $address = [LibFopSLopThreadStates]::StartAddress($id)
        $module = if ($address -ne 0) { ($modules | Where-Object { $address -ge $_.Start -and $address -lt $_.End } | Select-Object -First 1).Name } else { '' }
        $name = "$name [$module]".Trim()
    }
    $name = ($name -replace '\d+$', '').Trim()
    $names[$id] = $name
    $name
}

$count = $samples.Count
$span = $samples[$count - 1].Ms - $samples[0].Ms
'pid {0} thread {1} ({2}): {3} samples in {4:N1} s ({5:N0} a second)' -f $ViewerPid, $ThreadId, ("$(Get-ThreadName $ThreadId), priority $($samples[0].Priority)"), $count, ($span / 1000), ($count * 1000 / [math]::Max(1, $span))
# Each sample stands for the time until the next one.
$byState = @{}
for ($i = 0; $i -lt $count - 1; $i++) { $byState[$samples[$i].State] += $samples[$i + 1].Ms - $samples[$i].Ms }
'  time by state: ' + (($byState.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { '{0} {1:N0} ms ({2:N0}%)' -f $_.Key, $_.Value, (100 * $_.Value / $span) }) -join '; ')

# Stretches in which the thread never ran, by the state that held most of each.
$stretches = New-Object System.Collections.Generic.List[object]
$start = -1
for ($i = 0; $i -lt $count; $i++) {
    $off = $samples[$i].State -ne 'running'
    if ($off -and $start -lt 0) { $start = $i }
    if ((-not $off -or $i -eq $count - 1) -and $start -ge 0) {
        $end = $i
        $length = $samples[$end].Ms - $samples[$start].Ms
        if ($length -ge $MinStretchMs) {
            $inside = @{}
            for ($k = $start; $k -lt $end; $k++) { $inside[$samples[$k].State] += $samples[$k + 1].Ms - $samples[$k].Ms }
            $main = ($inside.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 1).Key
            $stretches.Add([pscustomobject]@{ Start = $start; End = $end; Ms = $length; Kind = $main; Ready = [double]$inside['ready'] })
        }
        $start = -1
    }
}
$stretchMs = ($stretches | Measure-Object Ms -Sum).Sum
'  stretches of {0} ms or more without running: {1}, {2:N0} ms; of that runnable without a processor {3:N0} ms' -f $MinStretchMs, $stretches.Count, $stretchMs, (($stretches | Measure-Object Ready -Sum).Sum)
$stretches | Group-Object Kind | Sort-Object { ($_.Group | Measure-Object Ms -Sum).Sum } -Descending | ForEach-Object {
    '    {0,-22} {1,4} stretches {2,7:N0} ms, longest {3:N0} ms' -f $_.Name, $_.Count, ($_.Group | Measure-Object Ms -Sum).Sum, ($_.Group | Measure-Object Ms -Maximum).Maximum
}
# Processor time of the other threads over the whole window, by name and priority at the time.
$all = @{}
for ($i = 0; $i -lt $count - 1; $i++) {
    $step = $samples[$i + 1].Ms - $samples[$i].Ms
    $pairs = $samples[$i].Running
    for ($r = 0; $r -lt $pairs.Length; $r += 2) {
        $key = "$(Get-ThreadName $pairs[$r]) p$($pairs[$r + 1])"
        if ($ByThread) { $key = "$key #$($pairs[$r])" }
        $all[$key] += $step
    }
}
'  other threads running over the window (p = base priority: 8 normal, 7 below normal, 6 lowest): ' + (($all.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First $Top | ForEach-Object { '{0} {1:N0} ms' -f $_.Key, $_.Value }) -join '; ')
# Who ran meanwhile, separately for the stretches spent ready and the ones spent waiting.
foreach ($kind in @('ready', 'wait')) {
    $ran = @{}
    $total = 0.0
    foreach ($stretch in $stretches) {
        for ($k = $stretch.Start; $k -lt $stretch.End; $k++) {
            if (($samples[$k].State -eq 'ready') -ne ($kind -eq 'ready')) { continue }
            $step = $samples[$k + 1].Ms - $samples[$k].Ms
            $total += $step
            $pairs = $samples[$k].Running
            for ($r = 0; $r -lt $pairs.Length; $r += 2) { $ran["$(Get-ThreadName $pairs[$r]) p$($pairs[$r + 1])"] += $step }
        }
    }
    if ($total -gt 0) {
        $label = if ($kind -eq 'ready') { 'runnable without a processor' } else { 'waiting' }
        "  running while it was $label in those stretches ($('{0:N0}' -f $total) ms; two processors can show 200%): " + (($ran.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First $Top | ForEach-Object { '{0} {1:N0}%' -f $_.Key, (100 * $_.Value / $total) }) -join '; ')
    }
}

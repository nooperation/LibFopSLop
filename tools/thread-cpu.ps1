#requires -Version 5.1
<#
.SYNOPSIS
  CPU time of every operating-system thread of a running viewer, native threads included, by name.

.DESCRIPTION
  The managed sample profiler only sees managed frames, and `tracewalk -- threads` therefore cannot say what the
  runtime's own threads (tiered JIT, garbage collector) or the graphics driver's threads cost. This lists every
  thread with its priority, its CPU time and a name: the thread description when one is set (".NET Tiered JIT",
  ".NET TP Worker", ".NET Server GC", and the names the viewer gives its own threads), otherwise the module its
  start address falls in ("[igd10um64xe.DLL]" is the Intel driver, "[av_libGLESv2.dll]" is ANGLE). The UI thread
  shows as a hexadecimal description followed by "[LibFopSLop.Avalonia.exe]".

  Without -Seconds the figures are cumulative since each thread started, which after a cold start is the cost of
  the load. With -Seconds they are the use during that window. Windows only (thread descriptions and start
  addresses come from kernel32 and ntdll).

.PARAMETER ViewerPid
  Process id; the first LibFopSLop.Avalonia process when omitted.

.PARAMETER Seconds
  Measure a window of this many seconds instead of the cumulative time.

.PARAMETER Top
  Rows to print (default 22).

.EXAMPLE
  tools/thread-cpu.ps1 -Seconds 10
#>
param([int]$ViewerPid = 0, [int]$Top = 22, [int]$Seconds = 0)
$ErrorActionPreference = 'Stop'
if ($ViewerPid -eq 0) { $ViewerPid = (Get-Process LibFopSLop.Avalonia | Select-Object -First 1).Id }
if (-not ('LibFopSLopThreadInfo' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LibFopSLopThreadInfo
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern int GetThreadDescription(IntPtr thread, out IntPtr description);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr thread, int infoClass, out IntPtr value, int length, IntPtr returned);

    // The thread's Win32 start address (ThreadQuerySetWin32StartAddress = 9); the module it falls in names a
    // native thread that has no description.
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
}
'@
}

function Read-ThreadTimes {
    $map = @{}
    (Get-Process -Id $ViewerPid).Threads | ForEach-Object { $map[$_.Id] = @($_.TotalProcessorTime.TotalMilliseconds, $_.PriorityLevel) }
    $map
}

$before = @{}
if ($Seconds -gt 0) { $before = Read-ThreadTimes; Start-Sleep -Seconds $Seconds }
$after = Read-ThreadTimes
$modules = (Get-Process -Id $ViewerPid).Modules | ForEach-Object {
    [pscustomobject]@{ Name = $_.ModuleName; Start = $_.BaseAddress.ToInt64(); End = $_.BaseAddress.ToInt64() + $_.ModuleMemorySize }
}
$rows = foreach ($id in $after.Keys) {
    $ms = $after[$id][0] - $(if ($before.ContainsKey($id)) { $before[$id][0] } else { 0 })
    $name = [LibFopSLopThreadInfo]::Describe($id)
    if (-not $name -or $name -match '^0x') {
        $address = [LibFopSLopThreadInfo]::StartAddress($id)
        $module = if ($address -ne 0) { ($modules | Where-Object { $address -ge $_.Start -and $address -lt $_.End } | Select-Object -First 1).Name } else { '' }
        $name = "$name [$module]".Trim()
    }
    [pscustomobject]@{ Id = $id; Ms = $ms; Priority = "$($after[$id][1])"; Name = $name }
}
$total = ($rows | Measure-Object Ms -Sum).Sum
$scope = if ($Seconds -gt 0) { ' in {0} s ({1:N0}% of a processor)' -f $Seconds, ($total / ($Seconds * 10)) } else { ' (cumulative)' }
'pid {0}: {1:N0} ms of CPU over {2} threads{3}' -f $ViewerPid, $total, @($rows).Count, $scope
$rows | Sort-Object Ms -Descending | Select-Object -First $Top | ForEach-Object {
    '  {0,8:N0} ms {1,5:N1}%  {2,-12} {3,6}  {4}' -f $_.Ms, (100 * $_.Ms / [math]::Max(1, $total)), $_.Priority, $_.Id, $_.Name
}
$groups = $rows | Group-Object { ($_.Name -replace '\d+$', '').Trim() } | ForEach-Object {
    [pscustomobject]@{ Name = $(if ($_.Name) { $_.Name } else { '(unnamed)' }); Ms = ($_.Group | Measure-Object Ms -Sum).Sum; Count = $_.Count }
}
'  by name: ' + (($groups | Sort-Object Ms -Descending | Select-Object -First 12 | ForEach-Object { '{0} x{1} {2:N0} ms' -f $_.Name, $_.Count, $_.Ms }) -join '; ')

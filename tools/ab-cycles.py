"""Compares two settings of a running viewer by processor time, finely enough for differences of a few ms a second.

The laptop's clock changes by a third within seconds, so two windows of 15 s with thread-cpu.ps1 say nothing about a
difference of 5 %. This switches between the settings every second or two in random order, reads the cycle counters of
the process and of the UI, compositor and graphics driver threads, and gives the mean difference with its standard
error. A run with the same setting twice must give zero. Windows only; thread names come from thread-cpu.ps1.

    python tools/ab-cycles.py "liteMode joined=false" "liteMode joined=true" --pairs 60
"""
import argparse
import ctypes
import json
import random
import re
import statistics
import subprocess
import time
import urllib.request
from ctypes import wintypes
from pathlib import Path

kernel = ctypes.WinDLL('kernel32', use_last_error=True)
COUNTER = ctypes.POINTER(ctypes.c_uint64)
for name in ('OpenThread', 'OpenProcess'):
    getattr(kernel, name).restype = wintypes.HANDLE
    getattr(kernel, name).argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
kernel.QueryThreadCycleTime.argtypes = [wintypes.HANDLE, COUNTER]
kernel.QueryProcessCycleTime.argtypes = [wintypes.HANDLE, COUNTER]
CLASSES = (('ui', 'LibFopSLop.Avalonia.exe'), ('compositor', 'DxgiRender'), ('driver', 'igd10'))


def request(base, path, body=None):
    data = None if body is None else json.dumps(body).encode()
    call = urllib.request.Request(base + path, data=data, headers={'Content-Type': 'application/json'})
    return json.load(urllib.request.urlopen(call, timeout=60))


def parse(text):
    action, *pairs = text.split()
    body = {'action': action}
    for pair in pairs:
        key, value = pair.split('=', 1)
        try:
            body[key] = json.loads(value)
        except ValueError:
            body[key] = value
    return body


def read(query, handle):
    value = ctypes.c_uint64()
    return value.value if query(handle, ctypes.byref(value)) else 0


class Meter:
    def __init__(self, pid):
        self.process = kernel.OpenProcess(0x1000, False, pid)
        script = Path(__file__).with_name('thread-cpu.ps1')
        listing = subprocess.run(
            ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(script), '-ViewerPid', str(pid), '-Top', '300'],
            stdin=subprocess.DEVNULL, capture_output=True, text=True).stdout
        self.threads = []
        for line in listing.splitlines():
            row = re.match(r'\s*[\d,.]+ ms\s+[\d.,]+\s*%\s+\S+\s+(\d+)\s+(.*)', line)
            kind = next((kind for kind, text in CLASSES if row and text in row[2]), None)
            if kind:
                self.threads.append((kind, kernel.OpenThread(0x0800, False, int(row[1]))))
        self.rate = self.cycles_per_second()

    @staticmethod
    def cycles_per_second():
        own = kernel.OpenThread(0x0800, False, kernel.GetCurrentThreadId())
        before, start = read(kernel.QueryThreadCycleTime, own), time.perf_counter()
        while time.perf_counter() - start < 0.3:
            pass
        return (read(kernel.QueryThreadCycleTime, own) - before) / (time.perf_counter() - start)

    def totals(self):
        result = {'total': read(kernel.QueryProcessCycleTime, self.process), **{kind: 0 for kind, _ in CLASSES}}
        for kind, handle in self.threads:
            result[kind] += read(kernel.QueryThreadCycleTime, handle)
        return result

    def window(self, seconds):
        before, start = self.totals(), time.perf_counter()
        time.sleep(seconds)
        after, elapsed = self.totals(), time.perf_counter() - start
        return {kind: (after[kind] - before[kind]) / self.rate * 1000 / elapsed for kind in before}


def main():
    options = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    options.add_argument('a')
    options.add_argument('b')
    options.add_argument('--pairs', type=int, default=60)
    options.add_argument('--seconds', type=float, default=1.2)
    options.add_argument('--settle', type=float, default=0.4)
    options.add_argument('--base', default='http://127.0.0.1:18767')
    options = options.parse_args()
    if options.pairs < 2:
        raise SystemExit('--pairs must be at least 2')
    settings = [parse(options.a), parse(options.b)]
    meter = Meter(request(options.base, '/status')['runtime']['processId'])
    windows = ([], [])
    for _ in range(options.pairs):
        for which in random.sample((0, 1), 2):
            request(options.base, '/input', settings[which])
            time.sleep(options.settle)
            windows[which].append(meter.window(options.seconds))
    for kind in windows[0][0]:
        change = [b[kind] - a[kind] for a, b in zip(*windows)]
        print('%-10s A %6.1f  B %6.1f  B-A %+6.1f +- %.1f ms of processor time a second' % (
            kind, statistics.mean(a[kind] for a in windows[0]), statistics.mean(b[kind] for b in windows[1]),
            statistics.mean(change), statistics.stdev(change) / len(change) ** 0.5))


if __name__ == '__main__':
    main()

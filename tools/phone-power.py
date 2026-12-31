"""Milliwatts of a Pixel's processor, graphics chip and memory from its own energy meters, over the cable.

usage: phone-power.py [--serial S] [--seconds N] [--title T] [--rails]

Reads Android's power rails through perfetto (a Pixel 6 or later has them), with any build of the app. Two runs of the same
view differ by about 2%; clock rates and processor time hide what this shows. Alternate two settings and compare medians.
"""
import argparse
import collections
import os
import subprocess

ADB = os.environ.get("ADB", r"D:\android-sdk\platform-tools\adb.exe")
TRACE = "/data/misc/perfetto-traces/fopslop-power.pf"
CONFIG = """buffers {{ size_kb: 4096 }}
data_sources {{ config {{ name: "android.power" android_power_config {{ battery_poll_ms: 500 collect_power_rails: true }} }} }}
duration_ms: {0}
"""
GROUPS = {
    "S2M_VDD_CPUCL2": "big cores", "S3M_VDD_CPUCL1": "middle cores", "S4M_VDD_CPUCL0": "little cores",
    "S2S_VDD_G3D": "graphics", "S8S_VDD_G3D_L2": "graphics",
    "S4S_VDD2H_MEM": "memory", "S5S_VDDQ_MEM": "memory", "S1M_VDD_MIF": "memory",
    "VSYS_PWR_DISPLAY": "display",
}


def varint(data, at):
    value = shift = 0
    while True:
        byte = data[at]
        at += 1
        value |= (byte & 127) << shift
        shift += 7
        if byte < 128:
            return value, at


def fields(data):
    at = 0
    while at < len(data):
        key, at = varint(data, at)
        kind = key & 7
        if kind == 0:
            value, at = varint(data, at)
        else:
            if kind == 2:
                size, at = varint(data, at)
            else:
                size = 8 if kind == 1 else 4
            value = data[at:at + size]
            at += size
        yield key >> 3, value


def read_rails(trace):
    names, readings = {}, collections.defaultdict(list)
    for number, packet in fields(trace):
        if number != 1:
            continue
        for part, rails in fields(packet):
            if part != 40:  # TracePacket.power_rails
                continue
            for kind, entry in fields(rails):
                if kind not in (1, 2):  # rail_descriptor, energy_data
                    continue
                entry = dict(fields(entry))
                index = entry.get(1, 0)
                if kind == 1:
                    names[index] = entry[2].decode()
                else:
                    readings[index].append((entry.get(2, 0), entry.get(3, 0)))  # ms, microwatt seconds
    return names, readings


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--serial")
    parser.add_argument("--seconds", type=int, default=12)
    parser.add_argument("--title", default="")
    parser.add_argument("--rails", action="store_true", help="also list every rail above 2 mW")
    options = parser.parse_args()
    adb = [ADB] + (["-s", options.serial] if options.serial else [])
    subprocess.run(adb + ["shell", f"perfetto --txt -c - -o {TRACE}"], input=CONFIG.format(options.seconds * 1000).encode(),
                   check=True, capture_output=True)
    trace = subprocess.run(adb + ["exec-out", "cat", TRACE], check=True, capture_output=True).stdout
    subprocess.run(adb + ["shell", "rm", "-f", TRACE], check=False, capture_output=True)
    names, readings = read_rails(trace)
    power, rails = collections.Counter(), {}
    for index, samples in readings.items():
        samples.sort()
        (start, first), (end, last) = samples[0], samples[-1]
        if end > start:
            rails[names.get(index, str(index))] = (last - first) / (end - start)
            power[GROUPS.get(names.get(index), "other")] += (last - first) / (end - start)
    if not power:
        raise SystemExit("The phone gave no readings: it has no power rails, or perfetto may not read them.")
    order = ["big cores", "middle cores", "little cores", "graphics", "memory", "display", "other"]
    print(options.title, ", ".join(f"{name} {power[name]:.0f}" for name in order), "mW")
    if options.rails:
        print("   ", ", ".join(f"{name} {value:.0f}" for name, value in sorted(rails.items(), key=lambda rail: -rail[1]) if value > 2))


if __name__ == "__main__":
    main()

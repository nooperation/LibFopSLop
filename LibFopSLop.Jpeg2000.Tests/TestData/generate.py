"""Regenerates the JPEG 2000 conformance vectors with the native OpenJPEG tools (test oracle only).

usage: python generate.py <openjpeg-bin-dir>
Writes m*.j2k and manifest.txt next to this script. Each manifest line is
  <file> <reduce> <layers> <truncate-bytes|0> <sha256 of opj_decompress -allow-partial raw output|FAIL>
"""
import hashlib, math, os, random, subprocess, sys, tempfile

bin_dir = sys.argv[1]
here = os.path.dirname(os.path.abspath(__file__))
tmp = tempfile.mkdtemp()
random.seed(3)

def image(w, h, c, bits=8, signed=False):
    b = bytearray()
    for ci in range(c):
        for y in range(h):
            for x in range(w):
                v = int(128 + 60 * math.sin(x * 0.23 + ci) + 50 * math.cos(y * 0.13 * (ci + 1)) + random.randint(-20, 20))
                v = max(0, min(255, v))
                if bits == 12: v = v * 16 + random.randint(0, 15)
                if bits == 16: v = v * 256 + random.randint(0, 255)
                if signed: v -= 1 << (bits - 1)
                if bits <= 8: b.append(v & 0xff)
                else: b += (v & 0xffff).to_bytes(2, 'big')
    return bytes(b)

sources = {
    'rgb': (96, 64, 3, 8, False), 'rgba': (96, 64, 4, 8, False), 'gray': (77, 41, 1, 8, False),
    'rgb12': (40, 24, 3, 12, False), 'gray16s': (32, 32, 1, 16, True), 'narrow': (16, 128, 4, 8, False),
}
raw = {}
for name, (w, h, c, bits, signed) in sources.items():
    path = os.path.join(tmp, name + '.raw')
    open(path, 'wb').write(image(w, h, c, bits, signed))
    raw[name] = (path, f"{w},{h},{c},{bits},{'s' if signed else 'u'}")

cases = [('rgb', ''), ('rgb', '-I'), ('rgba', '-I -r 50,20,5'), ('rgba', '-r 40,10,1')]
for p in ['LRCP', 'RLCP', 'RPCL', 'PCRL', 'CPRL']:
    cases.append(('rgb', f'-p {p} -c [32,32],[16,16] -r 30,10,1'))
    cases.append(('rgb', f'-I -p {p} -t 32,24 -n 3 -r 20,5'))
for m in [1, 2, 4, 8, 16, 32, 63]:
    cases.append(('rgb', f'-M {m} -r 40,10,2'))
    cases.append(('rgba', f'-I -M {m} -b 16,32'))
cases += [
    ('rgb', '-t 40,27 -T 13,7 -d 13,7 -n 3'), ('rgb', '-SOP -EPH -r 20,4'), ('rgb', '-I -SOP -EPH -c [64,64] -p RPCL'),
    ('rgb', '-POC T1=0,0,1,3,2,CPRL/T1=0,0,3,4,3,LRCP -r 10,3,1 -n 4'), ('rgb', '-TP R -t 64,32'), ('rgb', '-TP L -r 30,10,1'),
    ('rgb', '-TP C -I'), ('rgb', '-ROI c=0,U=3'), ('rgb', '-I -ROI c=1,U=5 -r 10'), ('rgb', '-s 2,2'),
    ('rgb', '-mct 0 -I'), ('rgb', '-n 1'), ('rgb', '-n 7 -I'), ('rgb', '-PLT -r 20,5'),
    ('gray', '-I -b 8,64'), ('gray', '-I -q 40,30'), ('gray', '-b 4,4'), ('rgb12', '-n 3'), ('rgb12', '-I -n 3 -r 10'),
    ('gray16s', ''), ('gray16s', '-I'), ('narrow', '-n 5 -r 40,20,10,1'), ('narrow', '-n 5 -I'),
]

def oracle(j2k_path, reduce, layers):
    out = os.path.join(tmp, 'out.raw')
    if os.path.exists(out): os.remove(out)
    subprocess.run([os.path.join(bin_dir, 'opj_decompress'), '-i', j2k_path, '-o', out, '-r', str(reduce), '-l', str(layers), '-allow-partial'],
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return hashlib.sha256(open(out, 'rb').read()).hexdigest() if os.path.exists(out) else 'FAIL'

lines = []
for f in os.listdir(here):
    if f.endswith('.j2k'): os.remove(os.path.join(here, f))
for i, (src, opts) in enumerate(cases, 1):
    name = f'm{i:03d}.j2k'
    path = os.path.join(here, name)
    rpath, fmt = raw[src]
    subprocess.run([os.path.join(bin_dir, 'opj_compress'), '-i', rpath, '-o', path, '-F', fmt] + opts.split(),
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    if not os.path.exists(path):
        print('encode failed:', src, opts); continue
    data = open(path, 'rb').read()
    lines.append(f'# {name}: {src} {opts}')
    for reduce, layers in [(0, 0), (1, 0), (2, 0), (0, 1)]:
        lines.append(f'{name} {reduce} {layers} 0 {oracle(path, reduce, layers)}')
    for fraction in [0.7, 0.3]:
        n = int(len(data) * fraction)
        tpath = os.path.join(tmp, 'trunc.j2k')
        open(tpath, 'wb').write(data[:n])
        lines.append(f'{name} 0 0 {n} {oracle(tpath, 0, 0)}')
open(os.path.join(here, 'manifest.txt'), 'w', newline='\n').write('\n'.join(lines) + '\n')
print(len(cases), 'cases')

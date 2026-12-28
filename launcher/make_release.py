"""make_release.py <built game folder> <version> <exe path inside it> <release url base> <out folder> [notes]
Writes manifest.json and .pack files. Pieces are cut where the content itself says so, so data that only moved is recognised and not downloaded again."""
import hashlib, json, os, sys, zlib
from concurrent.futures import ThreadPoolExecutor
import numpy as np
src, ver, exe, base, out = sys.argv[1:6]; notes = sys.argv[6] if len(sys.argv) > 6 else ''
LO, HI, BITS, LIMIT = 128 << 10, 2 << 20, 19, 1_900_000_000
T = np.random.default_rng(20541027).integers(0, 2 ** 32, 256, dtype=np.uint32)
def cuts(b):
    h = T[np.frombuffer(b, np.uint8)]
    for n in (1, 2, 4, 8, 16):
        g = h.copy(); g[n:] += h[:-n] << np.uint32(n); h = g
    c = np.flatnonzero((h >> np.uint32(32 - BITS)) == 0) + 1; at = 0; res = []
    while at < len(b):
        i = np.searchsorted(c, at + LO); e = int(c[i]) if i < len(c) else len(b); e = min(e, at + HI, len(b)); res.append((at, e)); at = e
    return res
def pack(x):
    z = zlib.compressobj(6, zlib.DEFLATED, -15); y = z.compress(x) + z.flush(); return hashlib.sha256(x).hexdigest(), x, (y if len(y) < len(x) * .97 else x)
os.makedirs(out, exist_ok=True); pieces, seen, files, packs, o, at = [], {}, [], [], None, 0
def newpack():
    global o, at
    if o: o.close()
    n = 'tomorrow-%s-%02d.pack' % (ver, len(packs) + 1); packs.append('%s/releases/download/v%s/%s' % (base, ver, n)); o = open(os.path.join(out, n), 'wb'); at = 0
newpack()
with ThreadPoolExecutor(8) as ex:
    for d, _, ns in sorted(os.walk(src)):
        for n in sorted(ns):
            p = os.path.join(d, n); rel = os.path.relpath(p, src).replace('\\', '/')
            if rel.startswith('Manifest_') or '/Saved/' in '/' + rel or rel.lower().endswith('.pdb'): continue
            ids = []; size = 0
            with open(p, 'rb') as f:
                tail = b''
                while True:
                    b = f.read(64 << 20); end = len(b) < 64 << 20; b = tail + b
                    if not b: break
                    cs = cuts(b); tail = b'' if end or len(cs) < 2 else b[cs[-1][0]:]
                    if tail: cs = cs[:-1]
                    for h, x, y in ex.map(pack, [b[i:j] for i, j in cs]):
                        if h not in seen:
                            if at + len(y) > LIMIT: newpack()
                            seen[h] = len(pieces); pieces.append([h, len(x), len(packs) - 1, at, len(y)]); o.write(y); at += len(y)
                        ids.append(seen[h]); size += len(x)
                    if end: break
            assert size == os.path.getsize(p), p; files.append(dict(path=rel, size=size, pieces=ids))
o.close(); m = dict(format=1, version=ver, exe=exe, notes=notes, packs=packs, pieces=pieces, files=files)
l = os.path.join(out, 'WhatRemainsOfTomorrowLauncher.exe')
if os.path.exists(l): m['launcher'] = dict(hash=hashlib.sha256(open(l, 'rb').read()).hexdigest(), url='%s/releases/download/v%s/WhatRemainsOfTomorrowLauncher.exe' % (base, ver))
json.dump(m, open(os.path.join(out, 'manifest.json'), 'w'), separators=(',', ':'))
print('files', len(files), 'pieces', len(pieces), 'game GB %.2f' % (sum(f['size'] for f in files) / 1e9), 'packs', [round(os.path.getsize(os.path.join(out, x.rsplit('/', 1)[1])) / 1e6) for x in packs])

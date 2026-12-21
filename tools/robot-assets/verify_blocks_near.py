# -*- coding: utf-8 -*-
"""几何归属核对：scene_static 中落在区域内的每个连通块，抽样顶点到参考网格（导出的分件 STL）三角形边的最短距离。

用法（freecadcmd 运行）：
  freecadcmd.exe verify_blocks_near.py -- <scene_static.stl> <最小x> <最小y> <最小z> <最大x> <最大y> <最大z> <参考stl>... [远距块json]

只算边距离：它只会高估真实距离，不会低估，因此"近"的结论可靠，"远"的需人工看。
大范围总成的包围盒内常套着别的设备（台架、支撑腿），仅凭包围盒核对会误删——删除前必须跑本脚本，
输出的远距块 json 交给 remove_components_from_scene.py 强制保留。"""
import io
import json
import struct
import sys

import numpy as np
sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="replace")
args = sys.argv[sys.argv.index("--") + 1:]
scene, lo_r, hi_r = args[0], np.array([float(v) for v in args[1:4]]), np.array([float(v) for v in args[4:7]])
refs = args[7:]
if refs and refs[-1].lower().endswith(".json"):
    refs, far_path = refs[:-1], refs[-1]
THRESH, PER_BLOCK = 25.0, 12

def load(p):
    d = open(p, "rb").read()
    n = min(struct.unpack_from("<i", d, 80)[0], (len(d) - 84) // 50)
    a = np.frombuffer(d, dtype=np.dtype([("n", "<f4", 3), ("v", "<f4", (3, 3)), ("a", "<u2")]), count=n, offset=84)
    return a["v"].astype(np.float64)

V = load(scene); n = len(V)
parent = np.arange(n)
def find(x):
    while parent[x] != x:
        parent[x] = parent[parent[x]]; x = parent[x]
    return x
seen = {}
for i in range(n):
    for j in range(3):
        k = tuple(np.round(V[i, j], 4))
        p = seen.setdefault(k, i)
        if p != i:
            a, b = find(i), find(p)
            if a != b: parent[a] = b
groups = {}
for i in range(n):
    groups.setdefault(find(i), []).append(i)

T = np.concatenate([load(r) for r in refs])
A, B, C = T[:, 0], T[:, 1], T[:, 2]
def seg(p, a, b):
    ab = b - a
    t = np.clip(np.einsum("ij,ij->i", p - a, ab) / np.maximum(np.einsum("ij,ij->i", ab, ab), 1e-30), 0, 1)
    return np.linalg.norm(a + ab * t[:, None] - p, axis=1)
def min_dist(p):
    return float(np.min(np.minimum(np.minimum(seg(p, A, B), seg(p, A, C)), seg(p, B, C))))

ok, bad = [], []
for idx in groups.values():
    P = V[idx].reshape(-1, 3)
    lo, hi = P.min(0), P.max(0)
    if not np.all(lo <= hi_r + 0.5) or not np.all(hi >= lo_r - 0.5):
        continue
    step = max(1, len(P) // PER_BLOCK)
    ds = [min_dist(P[k]) for k in range(0, len(P), step)]
    (ok if max(ds) <= THRESH else bad).append((len(idx), max(ds), lo, hi))
tot = lambda L: sum(x[0] for x in L)
if far_path:
    import json
    json.dump([[list(map(float, lo)), list(map(float, hi))] for _, _, lo, hi in bad], open(far_path, "w"))
print(f"参考网格 {len(T)} 面 | 区域内连通块 {len(ok) + len(bad)} 块：近距(<= {THRESH:.0f}mm) {len(ok)} 块 / {tot(ok)} 面；远距 {len(bad)} 块 / {tot(bad)} 面")
print("---- 远距块（不属于参考结构）")
for cnt, d, lo, hi in sorted(bad, reverse=True):
    print(f"  {cnt:6d} 面  最远抽样 {d:7.1f}mm  ({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")
print("---- 近距块中距离最大的 10 个")
for cnt, d, lo, hi in sorted(ok, key=lambda x: -x[1])[:10]:
    print(f"  {cnt:6d} 面  最远抽样 {d:7.1f}mm  ({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")

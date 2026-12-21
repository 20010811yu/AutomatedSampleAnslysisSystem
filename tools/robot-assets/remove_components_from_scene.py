# -*- coding: utf-8 -*-
"""按「共享顶点连通块」从 scene_static.stl 中删除某个 CAD 总成的几何，使其改由独立 STL 分件单独上色。

用法（freecadcmd 运行）：
  freecadcmd.exe remove_components_from_scene.py -- <scene_static.stl路径> <最小x> <最小y> <最小z> <最大x> <最大y> <最大z> [dry | apply] [叶子包围盒json]

背景：现用的 scene_static.stl 在 import_1218_scene.py 导出后还做过多次手工清理（去夹爪残留等），
全量重新导入无法复现，故按当初去夹爪残留的同一办法做外科手术——
  - 与目标范围相交、且包围盒完全落在范围内的连通块 → 整体删除；
  - 与范围相交但越界的连通块 → 保留并打印（需人工复核，通常是范围写小了或有别的零件穿插）；
  - 给出叶子包围盒 json（export_*.py 输出）时，额外核对每个待删连通块都落在该总成某个零件的包围盒内，
    对不上的保留并打印。
模式 dry 只打印统计；apply 执行修改（同目录不留备份，调用方自行备份）。
已用此工具拆出：相机结构「视场镜件」（2026-12-21，20 块 / 38585 面）、传送带总成 fenxishebei-04-00。
"""
import json
import os
import struct
import sys

TOL = 0.5  # 范围外容差（mm）


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    path = args[0]
    bounds = [float(v) for v in args[1:7]]
    mode = args[7] if len(args) > 7 else "dry"
    leaf_boxes = json.load(open(args[8], encoding="utf-8")) if len(args) > 8 else None
    lo_r = [b - TOL for b in bounds[:3]]
    hi_r = [b + TOL for b in bounds[3:]]

    data = open(path, "rb").read()
    header, n = data[:80], struct.unpack_from("<i", data, 80)[0]
    n = min(n, (len(data) - 84) // 50)
    offsets = [84 + i * 50 for i in range(n)]
    verts = [struct.unpack_from("<9f", data, o + 12) for o in offsets]

    # 并查集：共享顶点的三角形归为同一连通块
    parent = list(range(n))

    def find(x):
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    seen = {}
    for i, v in enumerate(verts):
        for j in (0, 3, 6):
            p = seen.setdefault(v[j:j + 3], i)
            if p != i:
                a, b = find(i), find(p)
                if a != b:
                    parent[a] = b

    groups = {}
    for i in range(n):
        groups.setdefault(find(i), []).append(i)

    def in_leaf(lo, hi):
        if leaf_boxes is None:
            return True
        return any(all(lo[k] >= lb[k] - 1.0 and hi[k] <= lb[k + 3] + 1.0 for k in range(3)) for lb in leaf_boxes)

    def overlaps(lo, hi):
        return all(lo[k] <= hi_r[k] and hi[k] >= lo_r[k] for k in range(3))

    def inside(lo, hi):
        return all(lo[k] >= lo_r[k] and hi[k] <= hi_r[k] for k in range(3))

    remove, removed_blocks, kept = set(), 0, []
    for idx in groups.values():
        xs = [c for i in idx for c in verts[i]]
        lo = (min(xs[0::3]), min(xs[1::3]), min(xs[2::3]))
        hi = (max(xs[0::3]), max(xs[1::3]), max(xs[2::3]))
        if overlaps(lo, hi) and inside(lo, hi) and in_leaf(lo, hi):
            remove.update(idx)
            removed_blocks += 1
        elif overlaps(lo, hi):
            kept.append((len(idx), lo, hi, "越界" if not inside(lo, hi) else "不属总成零件"))

    for cnt, lo, hi, why in sorted(kept, reverse=True):
        print(f"!! 保留（{why}）：{cnt} 面 ({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")

    print(f"{mode}: {n} 三角，待删连通块 {removed_blocks} 块 / {len(remove)} 面 → {n - len(remove)} 三角；范围内保留 {len(kept)} 块")
    if mode != "apply":
        return

    out = bytearray(header)
    out += struct.pack("<i", n - len(remove))
    for i, o in enumerate(offsets):
        if i not in remove:
            out += data[o:o + 50]
    with open(path, "wb") as f:
        f.write(out)
    print(f"已写入 {os.path.basename(path)}：{os.path.getsize(path) / 1048576:.1f} MB")


main()

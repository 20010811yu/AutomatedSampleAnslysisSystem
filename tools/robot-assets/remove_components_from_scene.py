# -*- coding: utf-8 -*-
"""按「共享顶点连通块」从 scene_static.stl 中删除某个 CAD 总成的几何，使其改由独立 STL 分件单独上色。

用法（freecadcmd 运行）：
  freecadcmd.exe remove_components_from_scene.py -- <scene_static.stl路径> <最小x> <最小y> <最小z> <最大x> <最大y> <最大z> [dry | apply] [对象包围盒json] [远距块json]

背景：现用的 scene_static.stl 在 import_1218_scene.py 导出后还做过多次手工清理（去夹爪残留等），
全量重新导入无法复现，故按当初去夹爪残留的同一办法做外科手术——
  - 与目标范围相交、且包围盒完全落在范围内的连通块 → 整体删除；
  - 与范围相交但越界的连通块 → 保留并打印（需人工复核，通常是范围写小了或有别的零件穿插）；
  - 给出对象包围盒 json（export_*.py 输出，[名称, 包围盒]）时，额外核对每个待删连通块都落在该总成某个具体对象的包围盒内，
    对不上的保留并打印；根容器自身的包围盒不计入（框内常套着别的设备）；
  - 给出远距块 json（verify_blocks_near.py 输出）时，这些到参考网格距离远的连通块强制保留。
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
    # 远距块（verify_blocks_near.py 输出）：到参考网格距离远的连通块不属于目标总成，强制保留
    far_blocks = json.load(open(args[9], encoding="utf-8")) if len(args) > 9 else []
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

    # 包围盒条目可为 [包围盒] 或 [对象名, 包围盒]；按体积升序，首个匹配即最紧的对象
    named = [(lb[0], lb[1]) if len(lb) == 2 else ("", lb) for lb in (leaf_boxes or [])]
    named.sort(key=lambda t: (t[1][3] - t[1][0]) * (t[1][4] - t[1][1]) * (t[1][5] - t[1][2]))

    def tightest(lo, hi):
        if leaf_boxes is None:
            return "", 0.0
        for name, b in named:
            if all(lo[k] >= b[k] - 1.0 and hi[k] <= b[k + 3] + 1.0 for k in range(3)):
                return name, (b[3] - b[0]) * (b[4] - b[1]) * (b[5] - b[2])
        return None, 0.0

    def overlaps(lo, hi):
        return all(lo[k] <= hi_r[k] and hi[k] >= lo_r[k] for k in range(3))

    def inside(lo, hi):
        return all(lo[k] >= lo_r[k] and hi[k] <= hi_r[k] for k in range(3))

    def is_far(lo, hi):
        return any(all(abs(lo[k] - fb[0][k]) <= 0.2 and abs(hi[k] - fb[1][k]) <= 0.2 for k in range(3)) for fb in far_blocks)

    remove, removed_blocks, kept, matched = set(), 0, [], []
    for idx in groups.values():
        xs = [c for i in idx for c in verts[i]]
        lo = (min(xs[0::3]), min(xs[1::3]), min(xs[2::3]))
        hi = (max(xs[0::3]), max(xs[1::3]), max(xs[2::3]))
        if not overlaps(lo, hi):
            continue
        name, vol = tightest(lo, hi)
        if name is not None and inside(lo, hi) and not is_far(lo, hi):
            remove.update(idx)
            removed_blocks += 1
            matched.append((vol, len(idx), name, lo, hi))
        else:
            why = "越界" if name is not None and not inside(lo, hi) else "距离核对不通过" if is_far(lo, hi) else "不属总成零件"
            kept.append((len(idx), lo, hi, why))

    for cnt, lo, hi, why in sorted(kept, reverse=True):
        print(f"!! 保留（{why}）：{cnt} 面 ({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")

    # 归属复核：匹配到的对象越大越可疑（大容器的包围盒内可能套着别的设备），列出体积前 12 名
    matched.sort(reverse=True)
    for vol, cnt, name, lo, hi in matched[:12]:
        print(f"?? 待删块 {cnt} 面匹配到大对象 {name or '(未命名)'} 对角 {vol ** (1 / 3):.0f}mm："
              f"({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")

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

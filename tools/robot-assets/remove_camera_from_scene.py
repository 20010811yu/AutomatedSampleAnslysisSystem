# -*- coding: utf-8 -*-
"""从 scene_static.stl 中删除三维监控相机结构（「视场镜件」模块）的几何，使其改由 camera.stl 单独上色。

用法（freecadcmd 运行）：
  freecadcmd.exe remove_camera_from_scene.py -- <scene_static.stl路径>

背景：现用的 scene_static.stl 在 import_1218_scene.py 导出后还做过多次手工清理（去夹爪残留等），
全量重新导入无法复现，故按当初去夹爪残留的同一办法做外科手术——按「共享顶点连通块」分组，
包围盒完全落在相机模块范围内的连通块整体删除（2026-12-21：20 块 / 38585 面，范围内删后为 0 面，范围外逐面比对无差异）。
范围内若有不属于相机的连通块（包围盒超出模块范围）会被保留并打印提示，需人工复核。
修改前会在同目录留 .bak 备份，校验通过后由调用方替换原文件。
"""
import os
import struct
import sys

# 相机模块全局包围盒（1218.FCStd「视场镜件」_X2_89C689C97EC44EF6_X0_，向外扩 0.5mm 容差）
LO = (909.5, 168.6, 778.6)
HI = (990.5, 335.5, 957.7)


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    path = args[0]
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
            key = v[j:j + 3]
            p = seen.setdefault(key, i)
            if p != i:
                a, b = find(i), find(p)
                if a != b:
                    parent[a] = b

    groups = {}
    for i in range(n):
        groups.setdefault(find(i), []).append(i)

    remove = set()
    kept_near = []
    removed_blocks = 0
    for idx in groups.values():
        xs = [c for i in idx for c in verts[i]]
        lo = (min(xs[0::3]), min(xs[1::3]), min(xs[2::3]))
        hi = (max(xs[0::3]), max(xs[1::3]), max(xs[2::3]))
        overlaps = all(lo[k] <= HI[k] and hi[k] >= LO[k] for k in range(3))
        inside = all(lo[k] >= LO[k] and hi[k] <= HI[k] for k in range(3))
        if overlaps and inside:
            remove.update(idx)
            removed_blocks += 1
        elif overlaps:
            kept_near.append((len(idx), lo, hi))

    for cnt, lo, hi in kept_near:
        print(f"!! 保留与相机范围相交但越界的连通块：{cnt} 面 "
              f"({lo[0]:.1f},{lo[1]:.1f},{lo[2]:.1f})-({hi[0]:.1f},{hi[1]:.1f},{hi[2]:.1f})")

    out = bytearray(header)
    out += struct.pack("<i", n - len(remove))
    for i, o in enumerate(offsets):
        if i not in remove:
            out += data[o:o + 50]

    bak = path + ".bak"
    if not os.path.exists(bak):
        with open(bak, "wb") as f:
            f.write(data)
    with open(path, "wb") as f:
        f.write(out)
    print(f"scene_static：{n} 三角 → {n - len(remove)} 三角（删除相机连通块 {removed_blocks} 块 / {len(remove)} 面），"
          f"备份 {os.path.basename(bak)}，{os.path.getsize(path) / 1048576:.1f} MB")


main()

# -*- coding: utf-8 -*-
"""按程序机器人各部件 STL 包围盒为模板，在 scene.json 中找出残留的同型号文件机器人部件。"""
import json
import os
import struct
import sys

assets = r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot"

def stl_bbox(path):
    with open(path, "rb") as f:
        data = f.read()
    if data[:5] == b"solid":
        raise ValueError(path)
    n = struct.unpack("<I", data[80:84])[0]
    xs, ys, zs = [], [], []
    off = 84
    for _ in range(n):
        for vi in range(3):
            x, y, z = struct.unpack("<3f", data[off + 12 + vi * 12: off + 24 + vi * 12])
            xs.append(x); ys.append(y); zs.append(z)
        off += 50
    return (min(xs), min(ys), min(zs)), (max(xs), max(ys), max(zs)), n

templates = {}
for f in os.listdir(assets):
    if f.lower().endswith(".stl"):
        lo, hi, n = stl_bbox(os.path.join(assets, f))
        templates[f] = (lo, hi, n)
        print(f"模板 {f:20s} bbox {tuple(round(v) for v in lo)} .. {tuple(round(v) for v in hi)}  三角 {n}")

scene = json.load(open(os.path.join(assets, "scene", "scene.json"), encoding="utf-8"))
TOL = 30.0  # mm 包围盒匹配容差
print("\n场景中与模板包围盒匹配的部件（= 残留的文件机器人部件）：")
count = 0
for p in scene["parts"]:
    lo = p["bbox_min"]; hi = p["bbox_max"]
    for name, (tlo, thi, n) in templates.items():
        if all(abs(lo[k] - tlo[k]) <= TOL and abs(hi[k] - thi[k]) <= TOL for k in range(3)):
            count += 1
            print(f"  {p['label'][:40]:40s} ≈ 模板 {name:20s} bbox {tuple(round(v) for v in lo)} .. {tuple(round(v) for v in hi)} 三角 {p['triangles']}")
            break
print(f"共 {count} 个残留部件")

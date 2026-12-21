# -*- coding: utf-8 -*-
"""D55X8 货架子结构 → 库位分件导出脚本。

用法（freecadcmd 运行）：
  freecadcmd.exe export_d55_slots.py -- <1218.FCStd路径> <输出目录>

- D55X8-025（25 子结构，标签 D55X8-A01..A25）→ 货架1 库位 A01..E05：
    n = 行(Y 位, +Y→-Y 为 A..E) ×5 + 层(Z 顶→底 为 1..5)，即 card 行=ABCDE[(n-1)/5]、列=(n-1)%5+1
- D55X8-057（32 子结构，标签 D55X8-B01..B32）→ 货架2 库位 P01..P32：
    n = 列(X 位, +X→-X 为 1..4) ×8 + 层(Z 顶→底 为 1..8)，即 card P{((n-1)%8)*4 + (n-1)/8 + 1}
- 每个子结构导出独立 STL（2.0mm/0.35°）+ slots.json 映射清单
- 注意：现用 slots.json 的库位号不采用本脚本的 P 编号——货架B 按 CAD 编号 Bnn（每层连排 4 列、自上而下 8 层，
  nn = (层-1)*4 + 列，与货架示意图 RackDirectory 相同），STL 文件名沿用 pnn.stl，cadLabel 字段记 CAD 标签；
  另有手工维护的 M01 / CA / CB 条目。重跑本脚本会覆盖 slots.json，勿直接使用其输出。
"""
import os
import sys
import json

import FreeCAD
import MeshPart

LINEAR_DEFLECTION = 2.0
ANGULAR_DEFLECTION = 0.35
ROW_LETTERS = "ABCDE"


def card_code_for_025(num: int) -> str:
    """D55X8-A{n}（1..25）→ 货架1 库位码（行 A..E × 列 1..5）。"""
    y_idx = (num - 1) // 5
    z_idx = (num - 1) % 5
    return f"{ROW_LETTERS[y_idx]}{z_idx + 1:02}"


def card_code_for_057(num: int) -> str:
    """D55X8-B{n}（1..32）→ 货架2 库位码（行 1..8 × 列 1..4，P 编号）。"""
    x_idx = (num - 1) // 8
    z_idx = (num - 1) % 8
    return f"P{z_idx * 4 + x_idx + 1:02d}"


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_dir = args[0], args[1]
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    slots = []
    for root_name, prefix, code_of in (("D55X8_1", "D55X8-A", card_code_for_025),
                                       ("D55X8_2", "D55X8-B", card_code_for_057)):
        root = next((o for o in doc.Objects if o.Name == root_name), None)
        if root is None:
            raise RuntimeError(f"{root_name} not found")
        for child in root.Group:
            label = child.Label
            if not label.startswith(prefix):
                continue
            num = int(label[len(prefix):])
            code = code_of(num)
            s = child.Shape.copy()
            s.Placement = child.getGlobalPlacement()
            mesh = MeshPart.meshFromShape(Shape=s, LinearDeflection=LINEAR_DEFLECTION,
                                          AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
            bb = s.BoundBox
            fname = f"slots/{code.lower()}.stl"
            mesh.write(os.path.join(out_dir, fname))
            slots.append({
                "positionCode": code,
                "cadLabel": label,
                "file": fname,
                "center": [round((bb.XMin + bb.XMax) / 2, 1),
                           round((bb.YMin + bb.YMax) / 2, 1),
                           round((bb.ZMin + bb.ZMax) / 2, 1)],
                "facets": mesh.CountFacets,
            })
            print(f"{code:4s} <- {label:12s} facets={mesh.CountFacets}")

    slots.sort(key=lambda e: e["positionCode"])
    with open(os.path.join(out_dir, "slots.json"), "w", encoding="utf-8") as f:
        json.dump({"comment": "货架库位 → D55X8 子结构分件映射（2026-12-19）；货架1 A01-E05<-D55X8-025(A01-A25)，货架2 P01-P32<-D55X8-057(B01-B32)",
                   "slots": slots}, f, ensure_ascii=False, indent=2)
    print(f"total slots: {len(slots)}")


main()

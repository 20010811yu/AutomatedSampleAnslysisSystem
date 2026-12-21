# -*- coding: utf-8 -*-
"""导出进料带待夹取位置的生产样（1218.FCStd 容器 fenxishebei-04-00 下的两个 Part）为场景坐标 STL：
  slots/ca.stl  ← \\X2\\4EA754C1\\X0\\          进料带A 的生产样待夹取位置（库位 CA）
  slots/cb.stl  ← Symmetry of \\X2\\4EA754C1\\X0\\  进料带B 的生产样待夹取位置（库位 CB，A 的镜像）

用法（freecadcmd 运行）：
  freecadcmd.exe export_conveyor_feed.py -- <fcstd路径> <输出目录(Assets/Robot/scene/slots)>

STL 即场景世界坐标（应用全局位姿，无额外变换），库位中心写入 slots.json 的 center。
两个 Part 是传送带带体（conveyor_a/b.stl）的兄弟节点，导出传送带时落在 conveyor_frame.stl 里，
须再用 remove_components_from_scene.py 按其包围盒从 conveyor_frame.stl 删除灰色静态副本，
否则样品被取走后仍留在原位。
"""
import os
import sys

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 0.5
ANGULAR_DEFLECTION = 0.3
ROOT = "fenxishebei_04_00"
TARGETS = (("ca.stl", "_X2_4EA754C1_X0_"), ("cb.stl", "Symmetry_of__X2_4EA754C1_X0_"))


def leaf_shapes(o):
    group = getattr(o, "Group", None) or []
    if group:
        for c in group:
            yield from leaf_shapes(c)
        return
    if hasattr(o, "Shape") and not o.Shape.isNull() and o.Shape.Solids:
        s = o.Shape.copy()
        s.Placement = o.getGlobalPlacement()
        yield s


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_dir = args[0], args[1]
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    root = next((o for o in doc.Objects if o.Name == ROOT), None)
    if root is None:
        print(f"!! 未找到传送带总成 {ROOT}")
        return

    for file, name in TARGETS:
        part = next((o for o in root.Group if o.Name == name), None)
        if part is None:
            print(f"!! {ROOT} 下未找到 {name}")
            continue

        shapes = list(leaf_shapes(part))
        mesh = Mesh.Mesh()
        for s in shapes:
            mesh.addMesh(MeshPart.meshFromShape(Shape=s, LinearDeflection=LINEAR_DEFLECTION,
                                                AngularDeflection=ANGULAR_DEFLECTION, Relative=False))
        path = os.path.join(out_dir, file)
        mesh.write(path)
        bb = mesh.BoundBox
        print(f"{file} ← {part.Label}：实体 {len(shapes)} 个，{mesh.CountFacets} 面，"
              f"包围盒（场景坐标）({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"
              f"  中心 ({(bb.XMin + bb.XMax) / 2:.1f},{(bb.YMin + bb.YMax) / 2:.1f},{(bb.ZMin + bb.ZMax) / 2:.1f})")


main()

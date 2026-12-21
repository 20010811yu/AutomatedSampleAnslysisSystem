# -*- coding: utf-8 -*-
"""导出三维监控的相机结构（1218.FCStd 模块「视场镜件」_X2_89C689C97EC44EF6_X0_）为 camera.stl，坐标为场景世界坐标。

用法（freecadcmd 运行）：
  freecadcmd.exe export_camera.py -- <fcstd路径> <输出stl路径>

模块内容：FV60 支架 + 海康威视相机 MV-CS050-10GMGC_ASM + 镜头 MVL-MF1228M-8MP-002 + 支座 SOLID001；
子件 SHELL（fenxishebei-BASE-19 下，Z=13902 的退化片）无实体，按叶子过滤自然排除。
导入场景时该模块被排除（import_1218_scene.py EXCLUDE_NAME_KEYWORDS），不进 scene_static，
由本脚本单独导出，挂 rig.json 的场景根（joint=null）并单独上色（Brush.Robot.Camera）。
"""
import os
import sys

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 1.0
ANGULAR_DEFLECTION = 0.35
MAX_TRIANGLES = 150000
MODULE_ROOT = "_X2_89C689C97EC44EF6_X0_"


def iter_leaf_shapes(o):
    """递归到叶子取几何（应用全局位姿 → 场景世界坐标）；无实体的叶子（如 SHELL）跳过。"""
    group = getattr(o, "Group", None) or []
    if group:
        for c in group:
            yield from iter_leaf_shapes(c)
        return
    if not hasattr(o, "Shape") or o.Shape.isNull() or not o.Shape.Solids:
        return
    s = o.Shape.copy()
    s.Placement = o.getGlobalPlacement()
    yield s


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_path = args[0], args[1]
    os.makedirs(os.path.dirname(out_path), exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    root = doc.getObject(MODULE_ROOT)
    if root is None:
        print(f"!! 未找到相机模块 {MODULE_ROOT}")
        return

    merged = Mesh.Mesh()
    tri = 0
    n_obj = 0
    for shape in iter_leaf_shapes(root):
        m = MeshPart.meshFromShape(Shape=shape, LinearDeflection=LINEAR_DEFLECTION,
                                   AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
        if m.CountFacets == 0:
            continue
        merged.addMesh(m)
        tri += m.CountFacets
        n_obj += 1
    if tri == 0:
        print("!! 未导出任何相机几何")
        return

    if tri > MAX_TRIANGLES:
        merged.decimate(2.0, 0.6)
        print(f"三角数超上限，抽稀后 {merged.CountFacets}")

    merged.write(out_path)
    bb = merged.BoundBox
    print(f"相机结构：实体 {n_obj} 个，包围盒（场景坐标）({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"
          f"  {merged.CountFacets} 三角，{os.path.getsize(out_path) / 1024:.0f} KB")


main()

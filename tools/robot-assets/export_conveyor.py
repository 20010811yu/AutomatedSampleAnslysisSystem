# -*- coding: utf-8 -*-
"""导出传送带总成（1218.FCStd fenxishebei-04-00，进料生产样放置用）为三个场景坐标 STL：
  conveyor_a.stl     传送带A：_CC01AC-W40-L1.715(5050)002（2 段带体，Y 84~154）
  conveyor_b.stl     传送带B：Symmetry of EMB03-W40-L1.572（2 段带体，A 的镜像，Y -76~-6）
  conveyor_frame.stl 传送带其余结构（机架/横梁/滚筒/电机/传感器/挡料块等）

用法（freecadcmd 运行）：
  freecadcmd.exe export_conveyor.py -- <fcstd路径> <输出目录(Assets/Robot/scene)> [<叶子包围盒json>]

STL 即场景世界坐标（应用全局位姿，无额外变换），挂 rig.json 场景根（joint=null）。
导入场景时该总成已不在 scene_static 中（remove_components_from_scene.py 按连通块删除），后续重新导入
须在 import_1218_scene.py 中排除 "fenxishebei_04_00" 子树。
总成内全部对象（叶子与容器）包围盒 json 供删除脚本核对 scene_static 中待删连通块是否都属于本总成。
"""
import json
import os
import sys

import FreeCAD
import Mesh
import MeshPart

ROOT = "fenxishebei_04_00"
BELT_A = "_CC01AC_W40_L1_715_5050_"
BELT_B = "Symmetry_of_EMB03_W40_L1_570"
# 与 import_1218_scene.py EXCLUDE_NAME_KEYWORDS 一致：总成末端这 6 件此前已被排除在场景外，保持不导出
EXCLUDE_NAME_KEYWORDS = ("fenxishebei-04-001", "fenxishebei-04-04", "fenxishebei-04-05")

BELT_LINEAR, BELT_ANGULAR = 1.0, 0.35
FRAME_LINEAR, FRAME_ANGULAR = 2.0, 0.5
MAX_TRIANGLES = 150000


def iter_leaf_shapes(o):
    """递归到叶子取几何（应用全局位姿 → 场景世界坐标）；无实体的叶子跳过。"""
    group = getattr(o, "Group", None) or []
    if group:
        for c in group:
            yield from iter_leaf_shapes(c)
        return
    if not hasattr(o, "Shape") or o.Shape.isNull() or not o.Shape.Solids:
        return
    s = o.Shape.copy()
    s.Placement = o.getGlobalPlacement()
    yield o, s


def is_excluded(o):
    name = (o.Name + " " + o.Label).lower()
    return any(k in name for k in EXCLUDE_NAME_KEYWORDS)


def mesh_of(shapes, linear, angular):
    merged = Mesh.Mesh()
    for s in shapes:
        merged.addMesh(MeshPart.meshFromShape(Shape=s, LinearDeflection=linear,
                                              AngularDeflection=angular, Relative=False))
    if merged.CountFacets > MAX_TRIANGLES:
        merged.decimate(2.0, 0.6)
    return merged


def fmt(bb):
    return f"({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_dir = args[0], args[1]
    leaf_boxes_path = args[2] if len(args) > 2 else None
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    root = next((o for o in doc.Objects if o.Name == ROOT), None)
    if root is None:
        print(f"!! 未找到传送带总成 {ROOT}")
        return

    def module_leaves(name):
        m = next((o for o in doc.Objects if o.Name == name), None)
        return {} if m is None else {o.Name: s for o, s in iter_leaf_shapes(m)}

    belt_a = module_leaves(BELT_A)
    belt_b = module_leaves(BELT_B)
    belt_set = set(belt_a) | set(belt_b)

    frame, skipped = [], []
    for o, s in iter_leaf_shapes(root):
        if o.Name in belt_set:
            continue
        if is_excluded(o):
            skipped.append(o.Label)
            continue
        frame.append(s)

    # 总成内全部对象（含容器）的包围盒：scene_static 中相邻子件会连成一个连通块，需按容器包围盒核对
    leaf_boxes = []
    stack = [root]
    while stack:
        o = stack.pop()
        stack.extend(getattr(o, "Group", None) or [])
        if hasattr(o, "Shape") and not o.Shape.isNull() and o.Shape.Solids:
            s = o.Shape.copy()
            s.Placement = o.getGlobalPlacement()
            bb = s.BoundBox
            leaf_boxes.append([bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax])

    for name, shapes, lin, ang in (("conveyor_a.stl", list(belt_a.values()), BELT_LINEAR, BELT_ANGULAR),
                                   ("conveyor_b.stl", list(belt_b.values()), BELT_LINEAR, BELT_ANGULAR),
                                   ("conveyor_frame.stl", frame, FRAME_LINEAR, FRAME_ANGULAR)):
        if not shapes:
            print(f"!! {name} 无几何")
            continue
        m = mesh_of(shapes, lin, ang)
        path = os.path.join(out_dir, name)
        m.write(path)
        print(f"{name}: 实体 {len(shapes)} 个，{m.CountFacets} 面，{os.path.getsize(path) / 1024:.0f} KB，包围盒 {fmt(m.BoundBox)}")

    print(f"其余结构按既有排除项跳过 {len(skipped)} 件：{skipped}")
    if leaf_boxes_path:
        with open(leaf_boxes_path, "w", encoding="utf-8") as f:
            json.dump(leaf_boxes, f)


main()

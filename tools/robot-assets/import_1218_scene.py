# -*- coding: utf-8 -*-
"""导入 1218.FCStd 场景（排除 ABB 机器人拷贝），并记录机器人底座 COMPOUND404 的全局位置。

用法（freecadcmd 运行）：
  freecadcmd.exe import_1218_scene.py -- <fcstd路径> <输出目录>

规则：
  - fenxishebei-01-00（ABB 机器人+夹爪整体拷贝）及其子对象 → 不加载；
  - 名称含 IRB1200/IRC5 的机器人模块对象（_Standard_rev0 聚合副本、Link 容器与 LinkN 实体）→ 不加载
    （机器人几何由程序 IRB1200 模型替代）；
  - COMPOUND404（机器人底座）→ 不导出几何，但记录其全局 Placement（位置 + 绕 Z 旋转角）到 scene.json；
  - 其余对象 → 垃圾过滤 + 场景框过滤 → 合并 scene_static.stl（decimate 15.0/0.6）。
"""
import os
import sys
import json
import math

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 5.0
ANGULAR_DEFLECTION = 0.7
SCENE_MIN = (-5000, -5000, -1000)
SCENE_MAX = (5000, 5000, 4000)
JUNK_TYPE_KEYWORDS = ("origin", "plane", "line", "point", "axis", "datum")

EXCLUDE_NAME_KEYWORDS = ("fenxishebei-01-00", "fenxishebei_01_00", "irb1200", "irc5")
BASE_LABEL = "COMPOUND404"


def is_excluded(obj):
    name = (obj.Name + " " + obj.Label).lower()
    return any(k in name for k in EXCLUDE_NAME_KEYWORDS)


def collect_excluded_tree(excluded_roots):
    """排除对象 + 其层级子对象（经 InList 递归引用）。"""
    seen = set()
    stack = list(excluded_roots)
    excluded = set()
    while stack:
        cur = stack.pop()
        if cur.Name in seen:
            continue
        seen.add(cur.Name)
        excluded.add(cur.Name)
        for o in cur.InList:
            if o.Name not in seen:
                stack.append(o)
    return excluded


def is_junk(obj):
    name = (obj.Name + " " + obj.Label).lower()
    typeid = obj.TypeId.lower()
    if any(k in typeid or k in name for k in JUNK_TYPE_KEYWORDS):
        return True
    if not hasattr(obj, "Shape"):
        return True  # App::Part 容器无直接 Shape（其子对象单独参与）
    shape = obj.Shape
    if shape.isNull() or len(shape.Solids) == 0:
        return True
    if shape.Volume <= 1.0:
        return True
    bb = shape.BoundBox
    if any(s > 1e6 for s in (bb.XLength, bb.YLength, bb.ZLength)):
        return True
    return False


def iter_shapes(o):
    """对象的几何：优先自身 Shape；App::Part 容器则递归其子对象（应用全局 Placement）。"""
    if hasattr(o, "Shape") and not o.Shape.isNull():
        s = o.Shape.copy()
        s.Placement = o.getGlobalPlacement()
        yield s
        return
    for c in getattr(o, "Group", []) or []:
        yield from iter_shapes(c)


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path = args[0]
    out_dir = args[1]
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)

    # ---- 排除集：机器人拷贝 + 机器人模块对象 ----
    excluded_roots = [o for o in doc.Objects if is_excluded(o)]
    excluded = collect_excluded_tree(excluded_roots)
    print(f"排除对象（机器人拷贝/模块）：{len(excluded)}")

    # ---- COMPOUND404 机器人底座位置记录 ----
    base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
    robot_base = None
    if base_obj is not None:
        gp = base_obj.getGlobalPlacement()
        z_axis = gp.Rotation.multVec(FreeCAD.Vector(0, 0, 1))
        rot_z = round(math.degrees(math.atan2(z_axis.y, z_axis.x)), 1)
        robot_base = {
            "position": [round(gp.Base.x, 1), round(gp.Base.y, 1), round(gp.Base.z, 1)],
            "rotZDeg": rot_z,
        }
        print(f"机器人底座 {BASE_LABEL} 全局位置：({gp.Base.x:.1f}, {gp.Base.y:.1f}, {gp.Base.z:.1f})  Z 旋转 {rot_z}°")
    else:
        print(f"!! 未找到 {BASE_LABEL}")

    # ---- 分类：COMPOUND404 不导出几何；其余非排除对象进场景 ----
    scene_objs = []
    for o in doc.Objects:
        if o.Name in excluded:
            continue
        if base_obj is not None and o.Name == base_obj.Name:
            continue  # 底座由程序机器人模型替代
        if not is_junk(o):
            scene_objs.append(o)
    print(f"场景对象：{len(scene_objs)}")

    # ---- 合并场景 ----
    merged_scene = Mesh.Mesh()
    tri = 0
    for o in scene_objs:
        try:
            for shape in iter_shapes(o):
                m = MeshPart.meshFromShape(Shape=shape, LinearDeflection=LINEAR_DEFLECTION,
                                           AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
                if m.CountFacets == 0:
                    continue
                merged_scene.addMesh(m)
                tri += m.CountFacets
        except Exception as ex:
            print(f"  [skip] {o.Label}: {ex}")

    # 场景框过滤
    keep = []
    for facet in merged_scene.Facets:
        pts = facet.Points
        ok = all(SCENE_MIN[k] <= p[k] <= SCENE_MAX[k] for p in pts for k in range(3))
        if ok:
            keep.append((FreeCAD.Vector(*pts[0]), FreeCAD.Vector(*pts[1]), FreeCAD.Vector(*pts[2])))
    merged_scene = Mesh.Mesh(keep)
    print(f"静态场景：{tri} 三角 → 过滤后 {merged_scene.CountFacets}")

    p = os.path.join(out_dir, "scene_static.stl")
    merged_scene.write(p)
    m2 = Mesh.Mesh(p)
    m2.decimate(15.0, 0.6)
    m2.write(p)
    print(f"scene_static.stl：{m2.CountFacets} 三角（{os.path.getsize(p) / 1048576:.1f} MB）")

    manifest = {
        "robotBasePlacement": robot_base,
        "excluded": ["fenxishebei-01-00（ABB机器人+夹爪）", "IRB1200/IRC5 机器人模块对象"],
        "parts_count": len(scene_objs),
    }
    with open(os.path.join(out_dir, "scene.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)
    print("==== 完成 ====")


main()

# -*- coding: utf-8 -*-
"""v2：过滤垃圾对象、粗网格化、合并为单一场景 STL。
用法：freecadcmd.exe import_fcstd_scene.py -- <fcstd路径> <输出目录>
"""
import os
import sys
import json

import FreeCAD
import Mesh
import MeshPart

ROBOT_NAME_KEYWORDS = ("robot", "irb", "机械臂", "abb")
JUNK_TYPE_KEYWORDS = ("origin", "plane", "line", "point", "axis", "datum")
# 文件机器人组成几何（无 IRB 名称但实测位于机器人包围盒内的对象，2026-12-17 人工圈注确认）
ALWAYS_SKIP_LABELS = ("scanner_lens", "scanner+lens", "solid", "shell", "compound476", "compound478", "compound499", "compound557")
# 已知真实周边件关键字：即使落在机器人包围盒内也不跳过
PERIPHERAL_KEYWORDS = ("MVL", "MV-CS", "E2E", "M5X", "M4X", "M3X", "M5.", "GL-", "D55X8",
                       "fenxishebei", "SIRIUS", "FV60", "MSBR", "放线")
# 与机器人包围盒重叠体积超过自身包围盒该比例 → 判为机器人组成几何
ROBOT_OVERLAP_RATIO = 0.3
# 网格精度（mm）：监控场景用粗网格控制三角形数量
LINEAR_DEFLECTION = 5.0
ANGULAR_DEFLECTION = 0.7


def is_robot_object(obj):
    name = (obj.Name + " " + obj.Label).lower()
    return any(k in name for k in ROBOT_NAME_KEYWORDS)


def is_always_skip(obj):
    name = (obj.Name + " " + obj.Label).lower()
    return any(k in name for k in ALWAYS_SKIP_LABELS)


def is_peripheral(obj):
    name = (obj.Name + " " + obj.Label)
    return any(k.lower() in name.lower() for k in PERIPHERAL_KEYWORDS)


def is_junk(obj):
    name = (obj.Name + " " + obj.Label).lower()
    typeid = obj.TypeId.lower()
    if any(k in typeid or k in name for k in JUNK_TYPE_KEYWORDS):
        return True
    shape = obj.Shape
    if shape.isNull() or len(shape.Solids) == 0:
        return True
    if shape.Volume <= 1.0:  # 无实体体积（曲面片/平面）
        return True
    bb = shape.BoundBox
    sizes = (bb.XLength, bb.YLength, bb.ZLength)
    if any(s > 1e6 for s in sizes):  # 无穷大/未计算包围盒
        return True
    return False


def is_hidden_recursive(obj):
    """对象自身或其任一祖先容器（App::Part/Group）被隐藏 → 视为隐藏（用户在 FreeCAD 里隐藏机器人后导出即跳过）。"""
    o = obj
    seen = set()
    while o is not None and o.Name not in seen:
        seen.add(o.Name)
        if getattr(o, "Visibility", True) is False:
            return True
        parent = None
        if hasattr(o, "getParentGeoFeatureGroup"):
            parent = o.getParentGeoFeatureGroup()
        if parent is None:
            for g in o.InList:
                if hasattr(g, "Group") and o in g.Group:
                    parent = g
                    break
        o = parent
    return False


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path = args[0]
    out_dir = args[1]
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)

    solids = [o for o in doc.Objects
              if hasattr(o, "Shape") and not o.Shape.isNull()
              and not is_hidden_recursive(o)]
    robots = [o for o in solids if is_robot_object(o)]

    # 机器人模块层级跳过：属于机器人对象（如 IRB1200_5-90_IRC5_Standard_rev0 模块）层级树下的
    # 所有子对象一律视为机器人几何（其名称可能不含 IRB 关键字，如模块内的通用命名子件）
    robot_names = {o.Name for o in robots} | {o.Label for o in robots}

    def belongs_to_robot_module(obj):
        for parent in obj.InList:
            if parent.Name in robot_names or parent.Label in robot_names:
                return True
            if parent.Name not in seen_parent:
                seen_parent.add(parent.Name)
                if belongs_to_robot_module(parent):
                    return True
        return False

    seen_parent = set()
    for o in solids:
        seen_parent.add(o.Name)
        if o not in robots and belongs_to_robot_module(o):
            robot_names.add(o.Name)
            robot_names.add(o.Label)

    module_skipped = [o for o in solids if o.Name in robot_names or o.Label in robot_names]
    parts = [o for o in solids if not is_junk(o) and o not in module_skipped]

    print(f"实体 {len(solids)}，机器人 {len(robots)}，机器人模块层级对象 {len(module_skipped)}，"
          f"垃圾过滤后部件 {len(parts)}")

    # 机器人基座位置（用于把场景平移到程序机器人原点）
    base_objs = [o for o in robots if "base" in (o.Name + o.Label).lower()]
    robot_placement = base_objs[0].getGlobalPlacement() if base_objs else FreeCAD.Placement()
    robot_origin = robot_placement.Base
    print(f"机器人基座全局位置：({robot_origin.x:.1f}, {robot_origin.y:.1f}, {robot_origin.z:.1f})")

    # 机器人总包围盒（用于几何重叠跳过：名称不含 IRB 但实为机器人组成几何的对象）
    robot_bb = None
    for o in robots:
        bb = o.Shape.BoundBox
        if robot_bb is None:
            robot_bb = FreeCAD.BoundBox(bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax)
        else:
            robot_bb.add(bb)
    print(f"机器人总包围盒：X {robot_bb.XMin:.0f}..{robot_bb.XMax:.0f}  "
          f"Y {robot_bb.YMin:.0f}..{robot_bb.YMax:.0f}  Z {robot_bb.ZMin:.0f}..{robot_bb.ZMax:.0f}")

    def overlaps_robot(obj):
        if is_peripheral(obj):
            return False
        if is_always_skip(obj):
            return True
        bb = obj.Shape.BoundBox
        ox = max(0, min(robot_bb.XMax, bb.XMax) - max(robot_bb.XMin, bb.XMin))
        oy = max(0, min(robot_bb.YMax, bb.YMax) - max(robot_bb.YMin, bb.YMin))
        oz = max(0, min(robot_bb.ZMax, bb.ZMax) - max(robot_bb.ZMin, bb.ZMin))
        ov = ox * oy * oz
        vol = bb.XLength * bb.YLength * bb.ZLength
        return vol > 0 and ov / vol > ROBOT_OVERLAP_RATIO

    skipped_robot_geom = 0
    kept_parts = []
    for o in parts:
        if overlaps_robot(o):
            skipped_robot_geom += 1
            continue
        kept_parts.append(o)
    print(f"几何重叠跳过（文件机器人组成几何）：{skipped_robot_geom} 个，保留周边部件 {len(kept_parts)} 个")
    parts = kept_parts

    merged = Mesh.Mesh()
    manifest_parts = []
    total_tri = 0
    for i, obj in enumerate(parts, start=1):
        try:
            shape = obj.Shape.copy()
            shape.Placement = obj.getGlobalPlacement()
            shape.translate(FreeCAD.Vector(-robot_origin.x, -robot_origin.y, -robot_origin.z))
            mesh = MeshPart.meshFromShape(Shape=shape, LinearDeflection=LINEAR_DEFLECTION,
                                          AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
            if mesh.CountFacets == 0:
                continue
            bb = mesh.BoundBox
            total_tri += mesh.CountFacets
            merged.addMesh(mesh)
            manifest_parts.append({
                "label": obj.Label,
                "bbox_min": [round(bb.XMin, 0), round(bb.YMin, 0), round(bb.ZMin, 0)],
                "bbox_max": [round(bb.XMax, 0), round(bb.YMax, 0), round(bb.ZMax, 0)],
                "triangles": mesh.CountFacets,
            })
        except Exception as ex:
            print(f"[skip] {obj.Label}: {ex}")

    print(f"合并部件 {len(manifest_parts)}，总三角形 {total_tri}")

    # 过滤场景框外的杂散三角形（部分装配体混入远坐标几何）
    SCENE_MIN = (-5000, -5000, -1000)
    SCENE_MAX = (5000, 5000, 4000)
    keep = []
    import FreeCAD as Fc
    for facet in merged.Facets:
        pts = facet.Points
        ok = all(SCENE_MIN[k] <= p[k] <= SCENE_MAX[k] for p in pts for k in range(3))
        if ok:
            keep.append((Fc.Vector(*pts[0]), Fc.Vector(*pts[1]), Fc.Vector(*pts[2])))
    print(f"场景框过滤：{total_tri} → {len(keep)} 三角形")
    merged = Mesh.Mesh(keep)

    # 网格抽稀（可用时）：进一步压三角形数量
    try:
        before = merged.CountFacets
        merged.decimate(15.0, 0.6)
        print(f"抽稀：{before} → {merged.CountFacets}")
    except Exception as ex:
        print(f"抽稀不可用，跳过：{ex}")

    bb = merged.BoundBox
    print(f"场景包围盒 X:{bb.XMin:.0f}..{bb.XMax:.0f}  Y:{bb.YMin:.0f}..{bb.YMax:.0f}  Z:{bb.ZMin:.0f}..{bb.ZMax:.0f}")

    out_path = os.path.join(out_dir, "scene_merged.stl")
    merged.write(out_path)
    print(f"已写出 {out_path}（{os.path.getsize(out_path) / 1024 / 1024:.1f} MB）")

    # 机器人基座绕 Z 旋转角（度）：程序机器人朝向对齐用
    import math
    rot = robot_placement.Rotation
    z_axis = rot.multVec(FreeCAD.Vector(0, 0, 1))
    robot_z_deg = round(math.degrees(math.atan2(z_axis.y, z_axis.x)), 1)

    manifest = {
        "robot_skipped_count": len(module_skipped),
        "robot_base": [round(robot_origin.x, 1), round(robot_origin.y, 1), round(robot_origin.z, 1)],
        "robotZRotationDeg": robot_z_deg,
        "robot_geom_skipped": skipped_robot_geom,
        "parts": manifest_parts,
    }
    with open(os.path.join(out_dir, "scene.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=2)
    print("==== 完成 ====")


main()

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
import re

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 5.0
ANGULAR_DEFLECTION = 0.7
SCENE_MIN = (-5000, -5000, -1000)
SCENE_MAX = (5000, 5000, 4000)
JUNK_TYPE_KEYWORDS = ("origin", "plane", "line", "point", "axis", "datum")

EXCLUDE_NAME_KEYWORDS = ("fenxishebei-01", "fenxishebei_01", "irb1200", "irc5",
    "scanner+lens", "e-elgps40", "solid005", "fenxishebei-01-02",
    "fenxishebei-04-001", "fenxishebei-04-04", "fenxishebei-04-05",
    "89c689c97ec44ef6",  # 视场镜件（三维监控相机结构：FV60 支架 + MV-CS050-10GMGC 相机 + MVL-MF1228M-8MP 镜头）→ export_camera.py 单独导出上色
    "jifashenbei-00")    # jifashenbei-00 / jifashenbei-001 顶层实体（光谱仪结构的激发设备主体与顶板）→ export_spectrometer.py 单独导出上色
BASE_LABEL = "COMPOUND404"


def is_excluded(obj):
    name_u = (obj.Name + " " + obj.Label).upper()
    name = (obj.Name + " " + obj.Label).lower()
    if re.search(r"COMPOUND(38[4-9]|39[0-9]|40[01])", name_u):
        return True  # 文件机器人腕部组件与散落螺栓（圈1）
    return any(k in name for k in EXCLUDE_NAME_KEYWORDS)


def collect_excluded_tree(excluded_roots):
    """排除根 + 其「容器包含」层级的子对象（Group 向下递归）。

    只向下遍历容器包含关系，不走通用依赖链（OutList 沿 BRep 依赖级联扩散会错误排除整个文档）、
    不向上走引用（会级联到同容器的场景设备）。
    """
    seen = set()
    stack = list(excluded_roots)
    excluded = set()

    def group_children(o):
        return getattr(o, "Group", None) or []

    while stack:
        cur = stack.pop()
        if cur.Name in seen:
            continue
        seen.add(cur.Name)
        excluded.add(cur.Name)
        for o in group_children(cur):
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


def iter_shapes(o, excluded):
    # fenxishebei-02-00 聚合实体单独分件导出（浅灰上色），不并入场景静态件
    if o.Name == "fenxishebei_02_00":
        return
    """对象的几何。

    Group 容器（如顶层装配 fenxishebei_00_00）即使有聚合 Shape 也必须递归子对象——
    否则被排除的机器人几何会随聚合 Shape 混入场景；跳过 excluded 中的子对象。
    递归到叶子（无 Group）时取自身 Shape（应用全局 Placement）。
    """
    group = getattr(o, "Group", None) or []
    if group:
        for c in group:
            if c.Name in excluded:
                continue  # 被排除的子树（机器人等）：不输出其几何
            yield from iter_shapes(c, excluded)
        return
    if hasattr(o, "Shape") and not o.Shape.isNull():
        s = o.Shape.copy()
        s.Placement = o.getGlobalPlacement()
        yield s


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path = args[0]
    out_dir = args[1]
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)

    # ---- 排除集：机器人模块子树（IRB1200_5-90_IRC5_Standard_rev0 容器及其 Group 子树）、
    #      IRB 命名散件（Link/Base 实体与装饰）、COMPOUND404 及其子树 ----
    # 注意：fenxishebei_01_00 是总装配容器（机器人模块与场景设备都在其 Group 下），
    # 不可整体排除——只排除其中的机器人模块子树，保留场景设备。
    robot_roots = []
    for o in doc.Objects:
        name_u = (o.Name + " " + o.Label).upper()
        if "IRB1200" not in name_u or "IRC5" not in name_u:
            continue
        if o.TypeId == "App::Part" and "STANDARD" in name_u:
            robot_roots.append(o)  # 机器人模块容器（向下 Group 递归覆盖全部 Link）
        elif "LINK" in name_u or "BASE" in name_u:
            robot_roots.append(o)  # 模块外的 Link/Base 散件
    base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
    if base_obj is not None:
        robot_roots.append(base_obj)
    # D55X8 货架子树（D55X8-025/D55X8-057，库位分件由 export_d55_slots.py 单独导出）不并入场景静态件
    # 传送带总成 fenxishebei-04-00 子树（export_conveyor.py 单独导出 conveyor_a/b/frame）不并入场景静态件
    # 光谱仪 fenxishebei-03-00 子树（export_spectrometer.py 单独导出 spectrometer_frame / zujian）不并入场景静态件
    for slot_root_name in ("D55X8_1", "D55X8_2", "fenxishebei_04_00", "fenxishebei_03_00"):
        slot_root = next((o for o in doc.Objects if o.Name == slot_root_name), None)
        if slot_root is not None:
            robot_roots.append(slot_root)
    excluded = collect_excluded_tree(robot_roots)
    print(f"排除对象（机器人模块子树/底座/散件）：{len(excluded)}")

    # ---- COMPOUND404 机器人底座位置记录 ----
    base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
    robot_base = None
    if base_obj is not None:
        gp = base_obj.getGlobalPlacement()
        # 偏航角取旋转后的本体 X 轴在世界 XY 面的方位角（Z 轴绕自身旋转不变，不能用于求偏航）
        x_axis = gp.Rotation.multVec(FreeCAD.Vector(1, 0, 0))
        rot_z = round(math.degrees(math.atan2(x_axis.y, x_axis.x)) % 360.0, 1)
        robot_base = {
            "position": [round(gp.Base.x, 1), round(gp.Base.y, 1), round(gp.Base.z, 1)],
            "rotZDeg": rot_z,
        }
        print(f"机器人底座 {BASE_LABEL} 全局位置：({gp.Base.x:.1f}, {gp.Base.y:.1f}, {gp.Base.z:.1f})  Z 旋转 {rot_z}°")
    else:
        print(f"!! 未找到 {BASE_LABEL}")

    # ---- 分类：COMPOUND404 不导出几何；机器人名称排除 + 排除树内的对象都跳过；其余进场景 ----
    scene_objs = []
    for o in doc.Objects:
        if o.Name in excluded or is_excluded(o):
            continue
        if base_obj is not None and o.Name == base_obj.Name:
            continue  # 底座由程序机器人模型替代
        if not is_junk(o):
            scene_objs.append(o)
    print(f"场景对象：{len(scene_objs)}")

    # ---- 漂浮杂件过滤：小零件（最大边 <800mm）与其他所有几何的包围盒间距 >50mm（完全悬空）→ 删除 ----
    boxes = []
    for o in scene_objs:
        s = o.Shape.copy()
        s.Placement = o.getGlobalPlacement()
        bb = s.BoundBox
        boxes.append((o, (bb.XMin, bb.YMin, bb.ZMin), (bb.XMax, bb.YMax, bb.ZMax),
                      max(bb.XLength, bb.YLength, bb.ZLength)))

    def bbox_gap(a_lo, a_hi, b_lo, b_hi):
        gaps = [max(0, b_lo[k] - a_hi[k]) for k in range(3)] + [max(0, a_lo[k] - b_hi[k]) for k in range(3)]
        return math.sqrt(sum(g * g for g in gaps))

    floating = []
    kept = []
    for i, (o, lo, hi, mx) in enumerate(boxes):
        if mx >= 800:
            kept.append(o)  # 结构大件不删
            continue
        near = False
        for j, (q, qlo, qhi, qmx) in enumerate(boxes):
            if j == i:
                continue
            if bbox_gap(lo, hi, qlo, qhi) <= 50.0:
                near = True
                break
        if near:
            kept.append(o)
        else:
            floating.append(o)

    print(f"漂浮杂件过滤：{len(scene_objs)} → 保留 {len(kept)}，删除悬浮 {len(floating)}")
    for o in floating[:20]:
        s = o.Shape.BoundBox
        print(f"  删除 {o.Label[:36]:36s} 中心({(s.XMin+s.XMax)/2:.0f},{(s.YMin+s.YMax)/2:.0f},{(s.ZMin+s.ZMax)/2:.0f})")
    scene_objs = kept

    # ---- 合并场景 ----
    merged_scene = Mesh.Mesh()
    tri = 0
    for o in scene_objs:
        try:
            for shape in iter_shapes(o, excluded):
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

# -*- coding: utf-8 -*-
"""导出光谱仪结构为两个场景坐标 STL：
  spectrometer_frame.stl  光谱仪整体（浅灰）：fenxishebei-03-00 容器（去掉 zujian）+ 顶层实体 jifashenbei-00 + jifashenbei-001
  zujian.stl             放置清理激发态的结构装置 zujian（fenxishebei-03-00 下的容器，4 实体）
  spark_stand.stl        激发台压紧夹具（1218.FCStd 容器 TCL16x75S(0,DMSG-1)_AllCATPart003，2 实体）：竖直装在激发台台面正上方，
                         样品放在其正下方的台面上（RobotSparkPlanner）。碰撞模型按悬空设备处理，2026-12-22 从 spectrometer_frame 拆出

用法（freecadcmd 运行）：
  freecadcmd.exe export_spectrometer.py -- <fcstd路径> <输出目录(Assets/Robot/scene)> [对象包围盒json]

激发台：jifashenbei-001 顶板上表面（Z≈532.8）。台面上方两组结构：SOLID009（YUF_D13_L35 下竖直圆柱，
X802.5~816.5 / Y-449.3~-435.2 / Z563.4~599.6，中心约 (809.5,-442.2)）与压紧夹具 TCL16x75S(0,DMSG-1)_AllCATPart003
（X775.4~841.5 / Y-492.2~-462.2 / Z648.0~788.0，轴线 X809.5 / Y-477.2，底面 Z648）；夹具正下方到台面之间为放样空间。
STL 即场景世界坐标（应用全局位姿，无额外变换），挂 rig.json 场景根（joint=null）。
对象包围盒 json（[名称, 包围盒] 列表，含容器）供 remove_components_from_scene.py 核对待删连通块归属。

注意（2026-12-22）：现用 spectrometer_frame.stl 不是本脚本重导的，而是用 remove_spark_stand_from_frame.py 从原文件中
剔除夹具三角形得到的（79845 → 74581 面）。整件重导会让光谱仪其余约 4% 的三角形重新细分（几何等价但顶点微差），
 spark_stand.stl 则由本脚本按 0.5mm/0.35° 细分导出（14926 面）。只单独更新夹具时不必重跑本脚本。
"""
import json
import os
import sys

import FreeCAD
import Mesh
import MeshPart

FRAME_ROOTS = ("fenxishebei_03_00", "Part__Feature1267", "Part__Feature1268")  # 后两者 = jifashenbei-00 / jifashenbei-001
ZUJIAN_ROOT = "zujian"
STAND_ROOT = "TCL16x75S_0_DMSG_1__AllCATPart"  # 激发台压紧夹具（TCL16x75S(0,DMSG-1)_AllCATPart003）

ZUJIAN_LINEAR, ZUJIAN_ANGULAR = 1.0, 0.35
FRAME_LINEAR, FRAME_ANGULAR = 2.0, 0.5
STAND_LINEAR, STAND_ANGULAR = 0.5, 0.35
MAX_TRIANGLES = 150000


def iter_nodes(o):
    """先序遍历子树（含自身）。"""
    yield o
    for c in (getattr(o, "Group", None) or []):
        yield from iter_nodes(c)


def global_shape(o):
    if not hasattr(o, "Shape") or o.Shape.isNull() or not o.Shape.Solids:
        return None
    s = o.Shape.copy()
    s.Placement = o.getGlobalPlacement()
    return s


def leaf_shapes(root, skip=frozenset()):
    for o in iter_nodes(root):
        if o.Name in skip:
            continue
        if getattr(o, "Group", None):
            continue
        s = global_shape(o)
        if s is not None:
            yield o, s


def mesh_of(shapes, linear, angular):
    merged = Mesh.Mesh()
    for s in shapes:
        merged.addMesh(MeshPart.meshFromShape(Shape=s, LinearDeflection=linear,
                                              AngularDeflection=angular, Relative=False))
    for _ in range(4):
        if merged.CountFacets <= MAX_TRIANGLES:
            break
        merged.decimate(2.0, 0.6)
    return merged


def fmt(bb):
    return f"({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_dir = args[0], args[1]
    boxes_path = args[2] if len(args) > 2 else None
    os.makedirs(out_dir, exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    roots = []
    for name in FRAME_ROOTS:
        o = doc.getObject(name)
        if o is None:
            print(f"!! 未找到对象 {name}")
            return
        roots.append(o)
    zujian = doc.getObject(ZUJIAN_ROOT)
    if zujian is None:
        print(f"!! 未找到 {ZUJIAN_ROOT}")
        return
    stand = doc.getObject(STAND_ROOT)
    if stand is None:
        print(f"!! 未找到 {STAND_ROOT}")
        return

    # zujian 整棵子树的叶子从整体中剔除
    zujian_leaves = {o.Name for o in iter_nodes(zujian) if not getattr(o, "Group", None)}
    zujian_shapes = [s for _, s in leaf_shapes(zujian)]
    # 激发夹具整棵子树同样从整体中剔除（单独导出、按悬空设备计入碰撞模型）
    stand_leaves = {o.Name for o in iter_nodes(stand) if not getattr(o, "Group", None)}
    stand_shapes = [s for _, s in leaf_shapes(stand)]
    frame_shapes = [(o, s) for r in roots for o, s in leaf_shapes(r, skip=zujian_leaves | stand_leaves)]

    # 根容器自身的包围盒不计入：它只是范围框，框内套着其他设备（台架、支撑腿），不能作为归属依据
    boxes = []
    for r in roots:
        for o in iter_nodes(r):
            if o is r and getattr(o, "Group", None):
                continue
            s = global_shape(o)
            if s is not None:
                bb = s.BoundBox
                boxes.append([o.Name, [bb.XMin, bb.YMin, bb.ZMin, bb.XMax, bb.YMax, bb.ZMax]])

    for name, shapes, lin, ang in (("spark_stand.stl", stand_shapes, STAND_LINEAR, STAND_ANGULAR),
                                   ("zujian.stl", zujian_shapes, ZUJIAN_LINEAR, ZUJIAN_ANGULAR),
                                   ("spectrometer_frame.stl", [s for _, s in frame_shapes], FRAME_LINEAR, FRAME_ANGULAR)):
        if not shapes:
            print(f"!! {name} 无几何")
            continue
        m = mesh_of(shapes, lin, ang)
        path = os.path.join(out_dir, name)
        m.write(path)
        print(f"{name}: 实体 {len(shapes)} 个，{m.CountFacets} 面，{os.path.getsize(path) / 1024:.0f} KB，包围盒 {fmt(m.BoundBox)}")

    if boxes_path:
        with open(boxes_path, "w", encoding="utf-8") as f:
            json.dump(boxes, f)
    print(f"对象包围盒 {len(boxes)} 条已写入 {boxes_path if boxes_path else '(未输出)'}")


main()

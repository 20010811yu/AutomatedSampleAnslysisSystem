# -*- coding: utf-8 -*-
"""导出机器人法兰夹爪（fenxishebei-01-00 末端执行器）为 gripper.stl，坐标为机器人自身坐标系。

用法（freecadcmd 运行）：
  freecadcmd.exe export_gripper.py -- <fcstd路径> <输出stl路径>

夹爪在 1218.FCStd 中是 fenxishebei_01_00（机器人+夹爪总成）下、挂在 Link6 法兰前方的 6 个对象：
  fenxishebei-01-01（夹爪本体）、E-ELGPS40-100-T0-L5（电动夹爪，含子件）、
  fenxishebei-01-02-1/-2/-001（夹指）、fenxishebei-01-03-1（附件）。
电动夹爪容器内 COMPOUND413 下的 COMPOUND408 / COMPOUND409 两个实体不导出（EXCLUDED_OBJECTS，2026-12-21 删除）。
导入场景时它们被排除（不进 scene_static），由本脚本单独导出并挂到 rig.json 的 J6 节点随腕部运动。

坐标换算：CAD 中机器人处于零位姿态，几何取全局位姿后左乘机器人总成全局位姿的逆，
即得到机器人自身坐标系下的夹爪（与 base_column/腕部 STL 同一坐标系，法兰面朝 +X）。
"""
import os
import sys

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 0.25
ANGULAR_DEFLECTION = 0.25
MAX_TRIANGLES = 150000

ROBOT_ROOT = "IRB1200_5_90_IRC5__Standard_rev0"
GRIPPER_ROOTS = (
    "Part__Feature676",                      # fenxishebei-01-01 夹爪本体
    "E_ELGPS40_100_T0_L5_AllCATPart",        # E-ELGPS40-100-T0-L5 电动夹爪（容器）
    "fenxishebei_01_02_1",                   # 夹指
    "fenxishebei_01_02_2",
    "fenxishebei_01_02_001",
    "fenxishebei_01_03_1",
)

# 夹爪总成中不导出的对象（2026-12-21 用户要求删除）：电动夹爪 E-ELGPS40 下 COMPOUND413（COMPOUND003）容器内的两个实体
EXCLUDED_OBJECTS = frozenset({
    "Part__Feature671",   # COMPOUND408
    "Part__Feature672",   # COMPOUND409
})


def iter_leaf_shapes(o, to_robot_frame):
    """递归到叶子取几何并换算到机器人自身坐标系（Group 容器无直接 Shape，逐子对象展开）；<see cref="EXCLUDED_OBJECTS"/> 中的对象跳过。"""
    if o.Name in EXCLUDED_OBJECTS:
        return
    group = getattr(o, "Group", None) or []
    if group:
        for c in group:
            yield from iter_leaf_shapes(c, to_robot_frame)
        return
    if not hasattr(o, "Shape") or o.Shape.isNull() or not o.Shape.Solids:
        return
    s = o.Shape.copy()
    s.Placement = to_robot_frame.multiply(o.getGlobalPlacement())
    yield s


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_path = args[0], args[1]
    os.makedirs(os.path.dirname(out_path), exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    robot = doc.getObject(ROBOT_ROOT)
    if robot is None:
        print(f"!! 未找到机器人总成 {ROBOT_ROOT}")
        return
    robot_gp = robot.getGlobalPlacement()
    to_robot_frame = robot_gp.inverse()
    print(f"机器人总成全局位姿：{robot_gp.Base}  旋转 {robot_gp.Rotation.Angle * 180 / 3.141592653589793:.1f}°")

    merged = Mesh.Mesh()
    tri = 0
    for name in GRIPPER_ROOTS:
        o = doc.getObject(name)
        if o is None:
            print(f"!! 未找到夹爪对象 {name}")
            continue
        n_obj = 0
        for shape in iter_leaf_shapes(o, to_robot_frame):
            m = MeshPart.meshFromShape(Shape=shape, LinearDeflection=LINEAR_DEFLECTION,
                                       AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
            if m.CountFacets == 0:
                continue
            merged.addMesh(m)
            tri += m.CountFacets
            n_obj += 1
        print(f"  {o.Label}: 实体 {n_obj} 个，累计 {tri} 三角")
    if tri == 0:
        print("!! 未导出任何夹爪几何")
        return

    if tri > MAX_TRIANGLES:
        merged.decimate(2.0, 0.6)
        print(f"三角数超上限，抽稀后 {merged.CountFacets}")

    merged.write(out_path)
    bb = merged.BoundBox
    print(f"夹爪（机器人自身坐标）包围盒：({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"
          f"  {merged.CountFacets} 三角，{os.path.getsize(out_path) / 1024:.0f} KB")


main()

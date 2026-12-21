# -*- coding: utf-8 -*-
"""导出手动进料位置的生产样（1218.FCStd 容器 D55X8 下的 SOLID）为 slots/m01.stl，坐标为场景世界坐标。

用法（freecadcmd 运行）：
  freecadcmd.exe export_manual_feed.py -- <fcstd路径> <输出stl路径>

手动进料结构为 fenxishebei-BASE-00 下的平板 fenxishebei-BASE-04-1（已随 scene_static.stl 渲染，无需单独导出）；
放在其上的样品 SOLID（30×30×8）由本脚本导出为库位分件 M01（slots.json），常驻显示为生产样色（Brush.Robot.ProductionSample）。
导入场景时 SOLID 随 fenxishebei-BASE-00 进了 scene_static，须用 remove_components_from_scene.py 按其包围盒删除，
否则灰色静态副本会与库位分件重叠，且样品被取走后仍留在原位。
"""
import os
import sys

import FreeCAD
import MeshPart

LINEAR_DEFLECTION = 2.0
ANGULAR_DEFLECTION = 0.35
SAMPLE_LABEL = "SOLID"
PARENT_LABEL = "D55X8"


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    fcstd_path, out_path = args[0], args[1]
    os.makedirs(os.path.dirname(out_path), exist_ok=True)

    doc = FreeCAD.openDocument(fcstd_path)
    parent = next((o for o in doc.Objects if o.Label == PARENT_LABEL), None)
    if parent is None:
        print(f"!! 未找到容器 {PARENT_LABEL}")
        return
    sample = next((c for c in parent.Group if c.Label == SAMPLE_LABEL), None)
    if sample is None:
        print(f"!! {PARENT_LABEL} 下未找到 {SAMPLE_LABEL}")
        return

    s = sample.Shape.copy()
    s.Placement = sample.getGlobalPlacement()
    mesh = MeshPart.meshFromShape(Shape=s, LinearDeflection=LINEAR_DEFLECTION,
                                  AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
    mesh.write(out_path)
    bb = s.BoundBox
    print(f"手动进料生产样 {SAMPLE_LABEL}：包围盒（场景坐标）({bb.XMin:.1f},{bb.YMin:.1f},{bb.ZMin:.1f})-({bb.XMax:.1f},{bb.YMax:.1f},{bb.ZMax:.1f})"
          f"  中心 ({(bb.XMin + bb.XMax) / 2:.1f},{(bb.YMin + bb.YMax) / 2:.1f},{(bb.ZMin + bb.ZMax) / 2:.1f})"
          f"  {mesh.CountFacets} 三角")


main()

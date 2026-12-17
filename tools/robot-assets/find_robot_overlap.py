# -*- coding: utf-8 -*-
"""找出与文件机器人（IRB 对象）包围盒重叠的导出部件（泄漏的机器人几何）。
用法：freecadcmd.exe find_robot_overlap.py -- <fcstd路径>
"""
import sys

import FreeCAD

ROBOT_NAME_KEYWORDS = ("robot", "irb", "机械臂", "abb")
# 已知周边件（非机器人）标签前缀/关键字，跳过不报
PERIPHERAL_KEYWORDS = ("MVL", "MV-CS", "MVL-MF", "E2E", "M5X", "M4X", "M3X", "M5.", "GL-", "D55X8",
                       "fenxishebei", "SIRIUS", "FV60", "MSBR", "COMPOUND50", "COMPOUND51",
                       "STEP", ".stp", "X-axis", "Y-axis", "Z-axis")


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    doc = FreeCAD.openDocument(args[0])

    solids = [o for o in doc.Objects
              if hasattr(o, "Shape") and not o.Shape.isNull()]
    robots = [o for o in solids if any(k in (o.Name + o.Label).lower() for k in ROBOT_NAME_KEYWORDS)]

    # 机器人总包围盒
    xmin = min(o.Shape.BoundBox.XMin for o in robots)
    ymin = min(o.Shape.BoundBox.YMin for o in robots)
    zmin = min(o.Shape.BoundBox.ZMin for o in robots)
    xmax = max(o.Shape.BoundBox.XMax for o in robots)
    ymax = max(o.Shape.BoundBox.YMax for o in robots)
    zmax = max(o.Shape.BoundBox.ZMax for o in robots)
    print(f"文件机器人总包围盒：X {xmin:.0f}..{xmax:.0f}  Y {ymin:.0f}..{ymax:.0f}  Z {zmin:.0f}..{zmax:.0f}")

    def overlap(bb):
        ox = max(0, min(xmax, bb.XMax) - max(xmin, bb.XMin))
        oy = max(0, min(ymax, bb.YMax) - max(ymin, bb.YMin))
        oz = max(0, min(zmax, bb.ZMax) - max(zmin, bb.ZMin))
        return ox * oy * oz

    print("与机器人包围盒重叠、且名称不含 IRB 的对象（= 泄漏的机器人几何候选）：")
    count = 0
    for o in solids:
        label = o.Label
        if any(k in (o.Name + label).lower() for k in ROBOT_NAME_KEYWORDS):
            continue
        if any(k.lower() in (label + o.Name).lower() for k in PERIPHERAL_KEYWORDS):
            continue
        bb = o.Shape.BoundBox
        ov = overlap(bb)
        vol = bb.XLength * bb.YLength * bb.ZLength
        if ov > 0 and vol > 0 and ov / vol > 0.3:
            count += 1
            print(f"  {o.Name:26s} label={label[:36]:36s} type={o.TypeId[:28]}  重叠体积 {ov:.0f}")
    print(f"共 {count} 个")


main()

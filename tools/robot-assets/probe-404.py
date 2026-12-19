# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")
o = next(o for o in doc.Objects if o.Label.upper() == "COMPOUND404")
gp = o.getGlobalPlacement()
bb = o.Shape.BoundBox
print("Placement.Base:", (round(gp.Base.x,1), round(gp.Base.y,1), round(gp.Base.z,1)))
print("BBox X: %.1f .. %.1f  (center %.1f)" % (bb.XMin, bb.XMax, (bb.XMin+bb.XMax)/2))
print("BBox Y: %.1f .. %.1f  (center %.1f)" % (bb.YMin, bb.YMax, (bb.YMin+bb.YMax)/2))
print("BBox Z: %.1f .. %.1f  (center %.1f, bottom %.1f)" % (bb.ZMin, bb.ZMax, (bb.ZMin+bb.ZMax)/2, bb.ZMin))
print("Solids:", len(o.Shape.Solids), " Volume:", round(o.Shape.Volume))
# 程序机器人 base_column 模板 bbox（本体系）: (-193,-119,0)..(119,120,234)
print("base_column 模板 bbox 中心(底面): (-37.0, 0.5, 0.0)")

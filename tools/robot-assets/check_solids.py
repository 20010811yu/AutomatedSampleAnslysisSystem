# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\last.FCStd")
# 程序机器人部件模板 bbox 尺寸（x,y,z）
templates = {
    "base_column": (312, 239, 234),
    "housing": (369, 126, 193),
    "lower_arm": (156, 236, 598),
    "upper_arm": (259, 263, 261),
    "wrist_disk": (5, 40, 40),
    "wrist_tilt": (133, 64, 97),
    "wrist_tubular": (213, 116, 143),
}
def size_match(bb):
    s = (bb.XLength, bb.YLength, bb.ZLength)
    for name, t in templates.items():
        if all(abs(s[k] - t[k]) <= 60 for k in range(3)):
            return name
    return None

for label in ("fenxishebei-01-00", "fenxishebei-02-00"):
    obj = next(o for o in doc.Objects if o.Label == label)
    shape = obj.Shape
    print(f"{label}: solids={len(shape.Solids)}")
    for i, s in enumerate(shape.Solids):
        bb = s.BoundBox
        m = size_match(bb)
        if m or bb.ZMax > 300:
            tag = f" ←≈ {m}" if m else ""
            if bb.ZMax > 500 or m:
                print(f"  solid{i}: bbox({bb.XMin:.0f},{bb.YMin:.0f},{bb.ZMin:.0f})..({bb.XMax:.0f},{bb.YMax:.0f},{bb.ZMax:.0f}) "
                      f"尺寸 {bb.XLength:.0f}x{bb.YLength:.0f}x{bb.ZLength:.0f} 体积 {s.Volume:.0f}{tag}")

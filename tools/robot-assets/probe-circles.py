# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")
EXCLUDE = ("fenxishebei-01-00", "fenxishebei_01_00", "irb1200", "irc5")
JUNK = ("origin", "plane", "line", "point", "axis", "datum")
def excluded(o):
    n = (o.Name + " " + o.Label).lower()
    return any(k in n for k in EXCLUDE)
def junk(o):
    n = (o.Name + " " + o.Label).lower()
    t = o.TypeId.lower()
    if any(k in t or k in n for k in JUNK): return True
    if not hasattr(o, "Shape"): return True
    s = o.Shape
    if s.isNull() or len(s.Solids) == 0 or s.Volume <= 1.0: return True
    bb = s.BoundBox
    return any(x > 1e6 for x in (bb.XLength, bb.YLength, bb.ZLength))

# 三个圈的世界坐标区域（按渲染视角推算）
zones = {
    "圈1(左,机器人上方)": (-200, 700, -400, 400, 600, 1100),
    "圈2(中,滑台下方)": (400, 1000, -400, 300, 500, 1050),
    "圈3(右,滑台右端)": (1400, 2200, -400, 400, 500, 1050),
}
for name, (x0,x1,y0,y1,z0,z1) in zones.items():
    print(f"==== {name} ====")
    rows = []
    for o in doc.Objects:
        if excluded(o) or junk(o): continue
        s = o.Shape.copy()
        s.Placement = o.getGlobalPlacement()
        bb = s.BoundBox
        cx, cy, cz = (bb.XMin+bb.XMax)/2, (bb.YMin+bb.YMax)/2, (bb.ZMin+bb.ZMax)/2
        if x0 <= cx <= x1 and y0 <= cy <= y1 and z0 <= cz <= z1:
            rows.append((cz, o, bb))
    rows.sort(key=lambda r: r[0])
    for cz, o, bb in rows:
        print(f"  {o.Name[:30]:30s} {o.Label[:32]:32s} X {bb.XMin:.0f}..{bb.XMax:.0f} Y {bb.YMin:.0f}..{bb.YMax:.0f} Z {bb.ZMin:.0f}..{bb.ZMax:.0f}")

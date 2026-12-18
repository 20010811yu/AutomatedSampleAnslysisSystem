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
rows = []
for o in doc.Objects:
    if excluded(o) or junk(o): continue
    s = o.Shape.copy()
    s.Placement = o.getGlobalPlacement()
    bb = s.BoundBox
    cx, cy, cz = (bb.XMin+bb.XMax)/2, (bb.YMin+bb.YMax)/2, (bb.ZMin+bb.ZMax)/2
    if cz < 500 or cz > 1100: continue
    if max(bb.XLength, bb.YLength, bb.ZLength) > 800: continue
    rows.append((cz, o, bb))
rows.sort(key=lambda r: r[0])
print("高处小零件（z 500..1100）:", len(rows))
for cz, o, bb in rows:
    print(f"  z中心{cz:.0f}  X {bb.XMin:.0f}..{bb.XMax:.0f}  Y {bb.YMin:.0f}..{bb.YMax:.0f}  Z {bb.ZMin:.0f}..{bb.ZMax:.0f}  {o.Label[:36]}")

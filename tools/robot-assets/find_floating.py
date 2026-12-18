# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")

EXCLUDE = ("fenxishebei-01-00", "fenxishebei_01_00", "irb1200", "irc5")
JUNK = ("origin", "plane", "line", "point", "axis", "datum")

def is_excluded(o):
    n = (o.Name + " " + o.Label).lower()
    return any(k in n for k in EXCLUDE)

def is_junk(o):
    n = (o.Name + " " + o.Label).lower()
    t = o.TypeId.lower()
    if any(k in t or k in n for k in JUNK): return True
    if not hasattr(o, "Shape"): return True
    s = o.Shape
    if s.isNull() or len(s.Solids) == 0 or s.Volume <= 1.0: return True
    bb = s.BoundBox
    return any(x > 1e6 for x in (bb.XLength, bb.YLength, bb.ZLength))

objs = [o for o in doc.Objects if not is_excluded(o)]
items = []
for o in objs:
    if is_junk(o): continue
    s = o.getGlobalPlacement() and o.Shape.copy()
    if s is None: continue
    s.Placement = o.getGlobalPlacement()
    bb = s.BoundBox
    items.append((o, (bb.XMin, bb.YMin, bb.ZMin), (bb.XMax, bb.YMax, bb.ZMax)))

print("场景几何对象:", len(items))
floaters = []
for i, (o, lo, hi) in enumerate(items):
    sx, sy, sz = hi[0]-lo[0], hi[1]-lo[1], hi[2]-lo[2]
    if max(sx, sy, sz) > 800: continue
    supported = False
    for j, (q, qlo, qhi) in enumerate(items):
        if i == j: continue
        ox = max(0, min(hi[0], qhi[0]) - max(lo[0], qlo[0]))
        oy = max(0, min(hi[1], qhi[1]) - max(lo[1], qlo[1]))
        if ox * oy > 0 and qlo[2] < lo[2] - 5 and qhi[2] > lo[2] - 200:
            supported = True
            break
    if not supported:
        floaters.append((lo[2], o, lo, hi, sx, sy, sz))

floaters.sort(key=lambda r: -r[0])
print("悬浮部件（下方无支撑）:", len(floaters))
for z, o, lo, hi, sx, sy, sz in floaters[:30]:
    print(f"  z={z:.0f}  {o.Label[:36]:36s} 中心({(lo[0]+hi[0])/2:.0f},{(lo[1]+hi[1])/2:.0f},{z:.0f}) 尺寸{sx:.0f}x{sy:.0f}x{sz:.0f}")

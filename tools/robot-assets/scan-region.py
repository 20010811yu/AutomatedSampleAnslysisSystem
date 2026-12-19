# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")
EXCLUDE = ("fenxishebei-01", "fenxishebei_01", "irb1200", "irc5",
    "scanner+lens", "e-elgps40", "solid005", "fenxishebei-01-02",
    "fenxishebei-04-001", "fenxishebei-04-04", "fenxishebei-04-05")
BASE_LABEL = "COMPOUND404"
import re
def is_excluded(obj):
    name_u = (obj.Name + " " + obj.Label).upper()
    name = (obj.Name + " " + obj.Label).lower()
    if re.search(r"COMPOUND(38[4-9]|39[0-9]|40[01])\b", name_u): return True
    return any(k in name for k in EXCLUDE)
robot_roots = []
for o in doc.Objects:
    name_u = (o.Name + " " + o.Label).upper()
    if "IRB1200" not in name_u or "IRC5" not in name_u: continue
    if o.TypeId == "App::Part" and "STANDARD" in name_u: robot_roots.append(o)
    elif "LINK" in name_u or "BASE" in name_u: robot_roots.append(o)
base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
if base_obj is not None: robot_roots.append(base_obj)
def gchildren(o): return getattr(o, "Group", None) or []
seen = set(); stack = list(robot_roots); excluded = set()
while stack:
    cur = stack.pop()
    if cur.Name in seen: continue
    seen.add(cur.Name); excluded.add(cur.Name)
    for c in gchildren(cur):
        if c.Name not in seen: stack.append(c)

X0,X1,Y0,Y1,Z0,Z1 = -300,600,-250,250,200,1000
hits = []
for o in doc.Objects:
    if o.Name in excluded or is_excluded(o): continue
    if not hasattr(o, "Shape") or o.Shape.isNull(): continue
    if len(getattr(o, "Group", []) or []) > 0: continue
    s = o.Shape.copy(); s.Placement = o.getGlobalPlacement()
    bb = s.BoundBox
    ix = max(0, min(X1,bb.XMax) - max(X0,bb.XMin))
    iy = max(0, min(Y1,bb.YMax) - max(Y0,bb.YMin))
    iz = max(0, min(Z1,bb.ZMax) - max(Z0,bb.ZMin))
    ov = ix*iy*iz
    vol = max(1, bb.XLength*bb.YLength*bb.ZLength)
    if ov > 5e5 and ov/vol > 0.15:
        hits.append((ov, o, bb, ov/vol))
hits.sort(key=lambda h:-h[0])
print("机器人区域残留候选:", len(hits))
for ov, o, bb, frac in hits[:20]:
    c = ((bb.XMin+bb.XMax)/2, (bb.YMin+bb.YMax)/2, (bb.ZMin+bb.ZMax)/2)
    print(f"  {o.Name[:30]:30s} {o.Label[:30]:30s} 中心({c[0]:.0f},{c[1]:.0f},{c[2]:.0f}) 尺寸{bb.XLength:.0f}x{bb.YLength:.0f}x{bb.ZLength:.0f} 覆盖{frac*100:.0f}%")

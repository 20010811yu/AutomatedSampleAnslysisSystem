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

# 机器人本体区域（更收紧：基座上方 300..1000，含臂展）
X0,X1,Y0,Y1,Z0,Z1 = -350,650,-300,300,150,1050
hits = []
for o in doc.Objects:
    if o.Name in excluded or is_excluded(o): continue
    if not hasattr(o, "Shape") or o.Shape.isNull(): continue
    s = o.Shape.copy(); s.Placement = o.getGlobalPlacement()
    bb = s.BoundBox
    ix = max(0, min(X1,bb.XMax) - max(X0,bb.XMin))
    iy = max(0, min(Y1,bb.YMax) - max(Y0,bb.YMin))
    iz = max(0, min(Z1,bb.ZMax) - max(Z0,bb.ZMin))
    ov = ix*iy*iz
    vol = max(1, bb.XLength*bb.YLength*bb.ZLength)
    if ov > 2e5 and ov/vol > 0.2:
        hits.append((ov, o, bb, ov/vol))
hits.sort(key=lambda h:-h[0])
print("机器人本体区域相交对象:", len(hits))
for ov, o, bb, frac in hits[:20]:
    print(f"  {o.Name[:30]:30s} {o.Label[:30]:30s} {o.TypeId[:14]:14s} X {bb.XMin:.0f}..{bb.XMax:.0f} Y {bb.YMin:.0f}..{bb.YMax:.0f} Z {bb.ZMin:.0f}..{bb.ZMax:.0f} 覆盖{frac*100:.0f}%")

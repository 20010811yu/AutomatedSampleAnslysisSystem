# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")
EXCLUDE_NAME_KEYWORDS = ("fenxishebei-01", "fenxishebei_01", "irb1200", "irc5",
    "scanner+lens", "e-elgps40", "solid005", "fenxishebei-01-02",
    "fenxishebei-04-001", "fenxishebei-04-04", "fenxishebei-04-05")
BASE_LABEL = "COMPOUND404"
import re
def is_excluded(obj):
    name_u = (obj.Name + " " + obj.Label).upper()
    name = (obj.Name + " " + obj.Label).lower()
    if re.search(r"COMPOUND(38[4-9]|39[0-9]|40[01])\b", name_u): return True
    return any(k in name for k in EXCLUDE_NAME_KEYWORDS)
robot_roots = []
for o in doc.Objects:
    name_u = (o.Name + " " + o.Label).upper()
    if "IRB1200" not in name_u or "IRC5" not in name_u: continue
    if o.TypeId == "App::Part" and "STANDARD" in name_u: robot_roots.append(o)
    elif "LINK" in name_u or "BASE" in name_u: robot_roots.append(o)
base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
if base_obj is not None: robot_roots.append(base_obj)
seen = set(); stack = list(robot_roots); excluded = set()
while stack:
    cur = stack.pop()
    if cur.Name in seen: continue
    seen.add(cur.Name); excluded.add(cur.Name)
    for c in getattr(cur, "Group", None) or []:
        if c.Name not in seen: stack.append(c)

top = next(o for o in doc.Objects if o.Label == "fenxishebei-00-00")
print("fenxishebei_00_00 Group 子对象数:", len(getattr(top, "Group", []) or []))
for c in getattr(top, "Group", []) or []:
    inex = c.Name in excluded
    bbs = "no-shape"
    if hasattr(c, "Shape") and not c.Shape.isNull():
        bb = c.Shape.BoundBox
        bbs = "X %.0f..%.0f Y %.0f..%.0f Z %.0f..%.0f" % (bb.XMin, bb.XMax, bb.YMin, bb.YMax, bb.ZMin, bb.ZMax)
    print(f"  {c.Name[:30]:30s} {c.Label[:30]:30s} 排除={inex} {bbs}")

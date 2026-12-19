# -*- coding: utf-8 -*-
import FreeCAD
doc = FreeCAD.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")

# 与 import_1218_scene.py 相同的排除逻辑
EXCLUDE_NAME_KEYWORDS = ("fenxishebei-01", "fenxishebei_01", "irb1200", "irc5",
    "scanner+lens", "e-elgps40", "solid005", "fenxishebei-01-02",
    "fenxishebei-04-001", "fenxishebei-04-04", "fenxishebei-04-05")
BASE_LABEL = "COMPOUND404"
import re

def is_excluded(obj):
    name_u = (obj.Name + " " + obj.Label).upper()
    name = (obj.Name + " " + obj.Label).lower()
    if re.search(r"COMPOUND(38[4-9]|39[0-9]|40[01])\b", name_u):
        return True
    return any(k in name for k in EXCLUDE_NAME_KEYWORDS)

robot_roots = []
for o in doc.Objects:
    name_u = (o.Name + " " + o.Label).upper()
    if "IRB1200" not in name_u or "IRC5" not in name_u:
        continue
    if o.TypeId == "App::Part" and "STANDARD" in name_u:
        robot_roots.append(o)
    elif "LINK" in name_u or "BASE" in name_u:
        robot_roots.append(o)
base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
if base_obj is not None:
    robot_roots.append(base_obj)

def group_children(o):
    return getattr(o, "Group", None) or []

seen = set(); stack = list(robot_roots); excluded = set()
while stack:
    cur = stack.pop()
    if cur.Name in seen: continue
    seen.add(cur.Name); excluded.add(cur.Name)
    for c in group_children(cur):
        if c.Name not in seen: stack.append(c)

# 机器人体积区域（文件机器人 bbox）
RX0, RX1, RY0, RY1, RZ0, RZ1 = -620, 640, -680, 680, -100, 1050

print("未排除且几何中心在机器人体积内的对象：")
leaked = []
for o in doc.Objects:
    if o.Name in excluded or is_excluded(o): continue
    if not hasattr(o, "Shape") or o.Shape.isNull(): continue
    if len(getattr(o, "Group", []) or []) > 0: continue  # 容器跳过（看叶子）
    try:
        s = o.Shape.copy(); s.Placement = o.getGlobalPlacement()
    except Exception: continue
    bb = s.BoundBox
    cx, cy, cz = (bb.XMin+bb.XMax)/2, (bb.YMin+bb.YMax)/2, (bb.ZMin+bb.ZMax)/2
    if RX0 <= cx <= RX1 and RY0 <= cy <= RY1 and RZ0 <= cz <= RZ1:
        vol = bb.XLength * bb.YLength * bb.ZLength
        leaked.append((vol, o, bb, cx, cy, cz))
leaked.sort(key=lambda r: -r[0])
print("泄漏对象数:", len(leaked))
for vol, o, bb, cx, cy, cz in leaked[:30]:
    print(f"  {o.Name[:30]:30s} {o.Label[:30]:30s} {o.TypeId[:14]:14s} 中心({cx:.0f},{cy:.0f},{cz:.0f}) "
          f"bbox {bb.XLength:.0f}x{bb.YLength:.0f}x{bb.ZLength:.0f}")

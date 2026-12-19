# -*- coding: utf-8 -*-
# 重新导出 scene_static（不做 decimate）+ 记录 COMPOUND404
import os
import sys
import json
import math

import FreeCAD
import Mesh
import MeshPart

LINEAR_DEFLECTION = 5.0
ANGULAR_DEFLECTION = 0.7
SCENE_MIN = (-5000, -5000, -1000)
SCENE_MAX = (5000, 5000, 4000)
JUNK_TYPE_KEYWORDS = ("origin", "plane", "line", "point", "axis", "datum")
EXCLUDE_NAME_KEYWORDS = ("fenxishebei-01-00", "fenxishebei_01_00", "irb1200", "irc5",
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

def collect_excluded_tree(roots):
    """排除根 + Group 向下递归子树（只走容器包含关系，不沿依赖链扩散）。"""
    seen = set(); stack = list(roots); out = set()
    while stack:
        cur = stack.pop()
        if cur.Name in seen: continue
        seen.add(cur.Name); out.add(cur.Name)
        stack.extend(getattr(cur, "Group", None) or [])
    return out

def is_junk(o):
    n = (o.Name + " " + o.Label).lower(); t = o.TypeId.lower()
    if any(k in t or k in n for k in JUNK_TYPE_KEYWORDS): return True
    if not hasattr(o, "Shape"): return True
    s = o.Shape
    if s.isNull() or len(s.Solids) == 0 or s.Volume <= 1.0: return True
    bb = s.BoundBox
    return any(x > 1e6 for x in (bb.XLength, bb.YLength, bb.ZLength))

def iter_shapes(o, excluded):
    if hasattr(o, "Shape") and not o.Shape.isNull() and not getattr(o, "Group", None):
        s = o.Shape.copy(); s.Placement = o.getGlobalPlacement(); yield s; return
    for c in getattr(o, "Group", None) or []:
        if c.Name in excluded: continue  # 被排除的子树（机器人）：跳过
        yield from iter_shapes(c, excluded)

out_dir = sys.argv[sys.argv.index("--")+2]
doc = FreeCAD.openDocument(sys.argv[sys.argv.index("--")+1])
excluded_roots = [o for o in doc.Objects if is_excluded(o)]
excluded = collect_excluded_tree(excluded_roots)
base_obj = next((o for o in doc.Objects if o.Label.upper() == BASE_LABEL), None)
robot_base = None
if base_obj is not None:
    gp = base_obj.getGlobalPlacement()
    z_axis = gp.Rotation.multVec(FreeCAD.Vector(0,0,1))
    robot_base = {"position": [round(gp.Base.x,1), round(gp.Base.y,1), round(gp.Base.z,1)],
                  "rotZDeg": round(math.degrees(math.atan2(z_axis.y, z_axis.x)),1)}
scene_objs = [o for o in doc.Objects if o.Name not in excluded and (base_obj is None or o.Name != base_obj.Name) and not is_junk(o)]
merged = Mesh.Mesh(); tri = 0
for o in scene_objs:
    try:
        for shape in iter_shapes(o, excluded):
            m = MeshPart.meshFromShape(Shape=shape, LinearDeflection=LINEAR_DEFLECTION, AngularDeflection=ANGULAR_DEFLECTION, Relative=False)
            if m.CountFacets == 0: continue
            merged.addMesh(m); tri += m.CountFacets
    except Exception as ex:
        print("skip", o.Label, ex)
keep = []
for facet in merged.Facets:
    pts = facet.Points
    if all(SCENE_MIN[k] <= p[k] <= SCENE_MAX[k] for p in pts for k in range(3)):
        keep.append((FreeCAD.Vector(*pts[0]), FreeCAD.Vector(*pts[1]), FreeCAD.Vector(*pts[2])))
merged = Mesh.Mesh(keep)
print("tri:", merged.CountFacets)
out = os.path.join(out_dir, "scene_static.stl")
merged.write(out)
print("size MB", os.path.getsize(out)/1048576)
with open(os.path.join(out_dir, "scene.json"), "w", encoding="utf-8") as f:
    json.dump({"robotBasePlacement": robot_base}, f, ensure_ascii=False, indent=2)
print("done")

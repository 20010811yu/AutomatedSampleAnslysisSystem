import Mesh
m = Mesh.Mesh(r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot\scene\scene_merged.stl")
print("facets:", m.CountFacets)
print("hasNaN:", m.hasNonManifolds and "nonmanifold-check", )
pts = m.Topology[0]
import math
nan = 0; huge = 0; degen = 0
for f in m.Facets:
    for p in f.Points:
        for k in range(3):
            v = p[k]
            if v != v: nan += 1
            elif abs(v) > 1e7: huge += 1
    e = [((p[1][k]-p[0][k])**2 + (p[2][k]-p[1][k])**2 + (p[0][k]-p[2][k])**2) ** 0.5 for k in range(0)]
print("NaN verts:", nan, "huge verts:", huge)
print("isSolid:", m.isSolid(), " nonManifolds:", m.hasNonManifolds(), " selfIntersect:", m.hasSelfIntersections(), " countPoints:", m.CountPoints)

import Mesh, os
m = Mesh.Mesh(r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot\scene\scene_merged.stl")
print("loaded", m.CountFacets)
m.decimate(3.0, 0.6)
print("decimate ->", m.CountFacets)
out = r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot\scene\scene_merged.stl"
m.write(out)
print("size MB", round(os.path.getsize(out)/1048576, 1))

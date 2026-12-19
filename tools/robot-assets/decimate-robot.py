# -*- coding: utf-8 -*-
# 机器人分件 STL 抽稀：监控场景视觉精度足够即可，降低 WPF 3D 逐帧渲染开销
import os
import Mesh

assets = r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot"
for f in ["base_column.stl", "upper_arm.stl", "lower_arm.stl", "housing.stl",
          "wrist_tubular.stl", "wrist_tilt.stl", "wrist_disk.stl"]:
    p = os.path.join(assets, f)
    m = Mesh.Mesh(p)
    before = m.CountFacets
    m.decimate(8.0, 0.6)  # 容差 8mm、削减 60%——监控场景视觉无明显损失
    m.write(p)
    print(f"{f:20s} {before} → {m.CountFacets}")

# 合成渲染：scene_static.stl + 程序机器人 STL（basePlacement 平移后），左前方视角
import Mesh
import FreeCADGui as Gui
import FreeCAD as App
import os

assets = r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot"
doc = App.newDocument("composite")

Mesh.insert(os.path.join(assets, "scene", "scene_static.stl"), doc.Name)

import FreeCAD
placement = FreeCAD.Placement(FreeCAD.Vector(110, 0, 0), FreeCAD.Rotation())
for f in ["base_column.stl", "upper_arm.stl", "lower_arm.stl", "housing.stl",
          "wrist_tubular.stl", "wrist_tilt.stl", "wrist_disk.stl"]:
    m = Mesh.Mesh(os.path.join(assets, f))
    m.Placement = placement
    Mesh.show(m, os.path.splitext(f)[0])

Gui.activeDocument().activeView().viewIsometric()
Gui.SendMsgToActiveView("ViewFit")
Gui.activeDocument().activeView().saveImage(r"C:\Users\YK\Desktop\composite_render.png", 1600, 1200, "Current")
print("RENDER_DONE")

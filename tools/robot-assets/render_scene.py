import Mesh
import FreeCADGui as Gui
import FreeCAD as App
import os

stl = r"D:\SpectroscopicAnalysis\SpectroscopicAnalysis\src\SpectroscopicAnalysis.Host\Assets\Robot\scene\scene_merged.stl"
doc = App.newDocument("scene")
Mesh.insert(stl, doc.Name)
Gui.activeDocument().activeView().viewIsometric()
Gui.SendMsgToActiveView("ViewFit")
Gui.activeDocument().activeView().saveImage(r"C:\Users\YK\Desktop\scene_render.png", 1600, 1200, "Current")
print("RENDER_DONE")

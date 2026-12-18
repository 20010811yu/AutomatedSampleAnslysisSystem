import FreeCAD as App
import FreeCADGui as Gui
import Mesh
import MeshPart

doc = App.openDocument(r"C:\Users\YK\Desktop\1218.FCStd")
candidate_labels = [
    "COMPOUND401", "COMPOUND384", "COMPOUND385", "COMPOUND386", "COMPOUND387", "COMPOUND388",
    "COMPOUND389", "COMPOUND390", "COMPOUND391", "COMPOUND392", "COMPOUND393", "COMPOUND394",
    "COMPOUND395", "COMPOUND396", "COMPOUND397", "COMPOUND398", "COMPOUND399", "COMPOUND400",
    "scanner+lens", "E-ELGPS40-100-T0-L5_AllCATPart", "COMPOUND405", "COMPOUND406", "COMPOUND407",
    "COMPOUND408", "COMPOUND410", "COMPOUND412", "COMPOUND413",
    "fenxishebei-04-001", "Symmetry of fenxishebei-04-001", "fenxishebei-04-05", "fenxishebei-04-04",
    "Symmetry of fenxishebei-04-04", "Symmetry of fenxishebei-04-05", "SOLID005", "fenxishebei-01-02-001",
    "COMPOUND557",
]
by_label = {o.Label: o for o in doc.Objects}

mesh_doc = App.newDocument("candidates")
merged = Mesh.Mesh()
count = 0
for label in candidate_labels:
    o = by_label.get(label)
    if o is None:
        print("missing:", label)
        continue
    s = o.Shape.copy()
    s.Placement = o.getGlobalPlacement()
    m = MeshPart.meshFromShape(Shape=s, LinearDeflection=2.0, AngularDeflection=0.5, Relative=False)
    merged.addMesh(m)
    count += 1
print("merged objects:", count, "triangles:", merged.CountFacets)
Mesh.show(merged, "candidates")
Gui.activeDocument().activeView().viewIsometric()
Gui.SendMsgToActiveView("ViewFit")
Gui.activeDocument().activeView().saveImage(r"C:\Users\YK\Desktop\candidates_render.png", 1600, 1200, "Current")
print("RENDER_DONE")

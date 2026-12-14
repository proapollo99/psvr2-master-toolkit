"""Nur lesend: Laedt ein Rendermodell ueber IVRRenderModels (so wie SteamVR es zeichnet) und vergleicht die Ecken mit der OBJ-Datei.
Zeigt, ob SteamVR beim Laden Achsen spiegelt/vertauscht. Aufruf: python probe_rendermodel.py [Name]"""
import os, sys, time, numpy as np, openvr
NAME = sys.argv[1] if len(sys.argv) > 1 else "{psvr2hands}psvr2hands_hell_left"
HIER = os.path.dirname(os.path.abspath(__file__))
openvr.init(openvr.VRApplication_Background); rm = openvr.VRRenderModels()
t0 = time.time(); model = None
while time.time() - t0 < 10:
    try: model = rm.loadRenderModel_Async(NAME); break
    except openvr.error_code.RenderModelError_Loading: time.sleep(0.1)
    except Exception as e: print("Fehler:", type(e).__name__, e); break
if model is not None:
    m = model.contents if hasattr(model, "contents") else model
    V = np.array([[m.rVertexData[i].vPosition.v[k] for k in range(3)] for i in range(m.unVertexCount)])
    print(NAME, "Ecken", m.unVertexCount, "Dreiecke", m.unTriangleCount)
    stil = NAME.split("}")[1]; obj = os.path.join(HIER, "treiber", "psvr2hands", "resources", "rendermodels", stil, stil + ".obj")
    O = np.array([[float(x) for x in z.split()[1:4]] for z in open(obj) if z.startswith("v ")])
    print("SteamVR min/max:", np.round(V.min(0), 4), np.round(V.max(0), 4)); print("OBJ     min/max:", np.round(O.min(0), 4), np.round(O.max(0), 4))
    for name, S in (("gleich", [1, 1, 1]), ("x gespiegelt", [-1, 1, 1]), ("z gespiegelt", [1, 1, -1]), ("y gespiegelt", [1, -1, 1])):
        Os = O * S; print(f"{name:13s}: Schwerpunkt-Abstand {np.linalg.norm(Os.mean(0) - V.mean(0)) * 1000:7.2f} mm, Huellen-Abweichung {np.abs(np.sort(Os, 0)[[0, -1]] - np.sort(V, 0)[[0, -1]]).max() * 1000:7.2f} mm")
    rm.freeRenderModel(model)
openvr.shutdown()

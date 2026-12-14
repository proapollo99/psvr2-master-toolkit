import json, numpy as np, sys
sys.argv = ["x", "aufnahmen/synth.json"]
json.dump({"T": [[[1,0,0,-0.04],[0,1,0,0],[0,0,1,0]], [[1,0,0,0.04],[0,1,0,0],[0,0,1,0]]], "E": 1016, "h": 1016, "frames": []}, open("aufnahmen/synth.json", "w"))
src = open("auswerten.py", encoding="utf-8-sig").read().split("def lauf")[0]
exec(src)
gx, gy = np.meshgrid(np.linspace(60, 956, 9), np.linspace(60, 956, 9))
px = np.stack([gx.ravel(), gy.ravel()], 1)
for cam in (0, 1):
    d, o, res = rays(cam, px, False)
    ang = np.degrees(np.arccos(np.clip(-d[:, 2], -1, 1)))
    print("Kamera", cam, "Residuum max", f"{res.max():.2e}", "Winkel zur optischen Achse: Mitte", round(float(np.degrees(0)) if False else ang[40], 1), "Rand max", round(float(ang.max()), 1))

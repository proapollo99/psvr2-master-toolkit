"""ONNX-Erkennung: Rueckfall auf MediaPipe, gleichzeitige Augen, sauberes Beenden. Aufruf: python test_gpu.py [gpu]  (ohne gpu: Prozessor)"""
import subprocess, sys, threading, numpy as np
KERN = """
import numpy as np, threading, dienst, auge_gpu
a = dienst.baue_augen("ART", 1016, 1016); assert isinstance(a[0], dienst.AugeSicher), "kein ONNX"
g = np.random.default_rng(0).integers(0, 255, (1016, 1016), np.uint8); F = []
def lauf(x):
    try: [x.run(g, k * 17) for k in range(60)]
    except Exception as e: F.append(e)
T = [threading.Thread(target=lauf, args=(x,)) for x in a]; [t.start() for t in T]; [t.join() for t in T]; assert not F and all(x.onnx for x in a), F
%s
for x in a: x.a = None
auge_gpu.schliesse(); print("fertig")
"""
RUECKFALL = """
class Kaputt:
    def run(self, *_): raise RuntimeError("weg (Test)")
a[0].a = Kaputt(); assert a[0].run(g, 5000) is not None and not a[0].onnx and a[1].onnx; assert a[0].run(g, 5017) is not None
"""
if __name__ == "__main__":
    for name, teil, n in (("gleichzeitig + Beenden", "", 8), ("Rueckfall auf MediaPipe", RUECKFALL, 2)):
        for k in range(n):
            p = subprocess.run([sys.executable, "-c", (KERN % teil).replace("ART", "gpu" if "gpu" in sys.argv else "cpu")], capture_output=True, text=True); assert p.returncode == 0 and "fertig" in p.stdout, (name, k, p.returncode, p.stdout[-300:], p.stderr[-600:])
        print("OK", name, f"{n}x", flush=True)
    print("ERGEBNIS: BESTANDEN")

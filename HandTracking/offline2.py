"""Vergleich: Rohbild-Detektion (det_voll.pkl) gegen entzerrten Ausschnitt. offline2.py <Ordner> [Schrittweite]"""
import sys, time, pickle, numpy as np, geom
from roi import Roi
ORD = sys.argv[1]; SCHR = int(sys.argv[2]) if len(sys.argv) > 2 else 1
PHASEN = [("ruhig", 5, 13), ("langsam", 13, 23), ("Rand", 23, 31), ("Brust", 31, 38), ("Arme", 38, 41)]
B = np.load(f"{ORD}/a_bilder.npy", mmap_mode="r"); Tz = np.load(f"{ORD}/zeiten.npy"); geom.T = [np.array(t) for t in np.load(f"{ORD}/kamera_T.npy")]
geom.undistort.__defaults__ = (14,)
E = B.shape[2] // 2
voll = pickle.load(open(f"{ORD}/det_voll.pkl", "rb")); roi = [Roi(), Roi()]
OR = [0.04, 0.0391993, 0.0808914]
def paare(r0, r1, o0, o1):
    c = []
    for a in r0:
        for b in r1:
            P, gaps, front = geom.tri(o0, a, o1, b)
            if front.all() and np.isfinite(P).all() and gaps.mean() < 0.02 and 0.08 < np.linalg.norm(P[0]) < 1.0 and 0.05 < np.linalg.norm(P[9] - P[0]) < 0.14: c.append((gaps.mean(), P))
    c.sort(key=lambda x: x[0]); return [x[1] for x in c[:2]]
o0, o1 = geom.T[0][:, 3], geom.T[1][:, 3]
res = {}; t0 = time.perf_counter(); n = 0
for i in range(0, len(Tz), SCHR):
    st = []
    for e in (0, 1):
        rr = []
        for lab, px in voll[i][e]:
            o = roi[e].run(e, B[i][:, e * E:(e + 1) * E], px)
            if o: rr.append(o[1])
        st.append(rr)
    res[i] = paare(st[0], st[1], o0, o1)
    st0 = [geom.rays(0, px, False)[0] for _, px in voll[i][0]]; st1 = [geom.rays(1, px, False)[0] for _, px in voll[i][1]]
    res[("roh", i)] = paare(st0, st1, o0, o1); n += 1
print("Rechenzeit je Bild ms:", round((time.perf_counter() - t0) / n * 1000, 1))
for name, a, b in PHASEN:
    idx = [i for i in range(0, len(Tz), SCHR) if a <= Tz[i] < b]
    out = []
    for key in (lambda i: i, lambda i: ("roh", i)):
        zw = [i for i in idx if len(res[key(i)]) == 2]   # nur Bilder mit beiden Haenden: Identitaet = links/rechts nach x
        k = 9; jit = None
        if len(zw) > 3 * k:
            js = []
            for h in (0, 1):
                W = np.array([sorted(res[key(i)], key=lambda P: P[0][0])[h][0] for i in zw])
                sm = np.stack([np.convolve(W[:, d], np.ones(k) / k, "same") for d in range(3)], 1); js.append(float(np.sqrt(((W - sm)[k:-k] ** 2).sum(1).mean()) * 1000))
            jit = round(float(np.mean(js)), 1)
        out.append(f"beide Haende {100*len(zw)/max(1,len(idx)):3.0f}% Zittern {jit} mm")
    print(f"{name:8s} Ausschnitt: {out[0]} | Rohbild: {out[1]}")

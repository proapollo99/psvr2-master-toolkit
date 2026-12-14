"""Offline-Versuch auf der Rohaufnahme: offline.py <Ordner> <Verfahren>   (Verfahren: voll)
Misst je Phase: Erkennungsrate (beide Augen) und Zittern des 3D-Handgelenks."""
import sys, time, pickle, numpy as np, geom
ORD, VERF = sys.argv[1], sys.argv[2]
PHASEN = [("ruhig", 5, 13), ("langsam", 13, 23), ("Rand", 23, 31), ("Brust", 31, 38), ("Arme", 38, 41)]   # Aufnahmezeit s (Phasenstart ca. 5 s nach Aufnahmestart)
B = np.load(f"{ORD}/a_bilder.npy", mmap_mode="r"); Tz = np.load(f"{ORD}/zeiten.npy"); geom.T = [np.array(t) for t in np.load(f"{ORD}/kamera_T.npy")]
geom.undistort.__defaults__ = (14,)
E = B.shape[2] // 2; H = B.shape[1]
import dienst
if VERF == "voll":
    augen = [dienst.Auge(E, H), dienst.Auge(E, H)]
    def detektiere(i):
        return [augen[e].run(B[i][:, e * E:(e + 1) * E], i * 17) for e in (0, 1)]
else: raise SystemExit("Verfahren unbekannt")
res = []; t0 = time.perf_counter()
for i in range(len(Tz)):
    f = detektiere(i); res.append(f)
print("Rechenzeit je Bild ms:", round((time.perf_counter() - t0) / len(Tz) * 1000, 1))
pickle.dump(res, open(f"{ORD}/det_{VERF}.pkl", "wb"))
# Auswertung
for name, a, b in PHASEN:
    idx = [i for i in range(len(Tz)) if a <= Tz[i] < b]
    n0 = sum(bool(res[i][0]) for i in idx); n1 = sum(bool(res[i][1]) for i in idx)
    paare = []
    for i in idx:
        best = []
        for _, pa in res[i][0]:
            for _, pb in res[i][1]:
                r = dienst.stereo(pa, pb)
                if r: best.append(r)
        best.sort(key=lambda r: r[1]); paare.append([r[0] for r in best[:2]])
    mit = sum(bool(p) for p in paare)
    # Zittern: Handgelenk von Hand mit kleinstem x (links) / groesstem x, Abweichung vom gleitenden Mittel
    Wl = np.array([min(p, key=lambda P: P[0][0])[0] for p in paare if p])
    k = 9; jit = None
    if len(Wl) > 3 * k:
        sm = np.stack([np.convolve(Wl[:, d], np.ones(k) / k, "same") for d in range(3)], 1)
        jit = round(float(np.sqrt(((Wl - sm)[k:-k] ** 2).sum(1).mean()) * 1000), 1)
    print(f"{name:8s} Bilder {len(idx):4d} | Auge0 {100*n0/max(1,len(idx)):3.0f}% Auge1 {100*n1/max(1,len(idx)):3.0f}% | Stereo-Bilder {100*mit/max(1,len(idx)):3.0f}% | Zittern Handgelenk mm: {jit}")

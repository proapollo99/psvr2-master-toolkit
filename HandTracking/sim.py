"""Spielt die aufgezeichneten Detektionen durch den Tracker (wie live, ~35 Posen/s) und misst Zittern/Sprünge/Aussetzer.
sim.py <Ordner> [mc beta ...]  (mehrere Paare moeglich: 0.5 4  1 8)"""
import sys, pickle, numpy as np, geom
from tracker import Tracker
O = sys.argv[1]; par = [float(x) for x in sys.argv[2:]] or [0.5, 4.0]
PHASEN = [("ruhig", 5, 13), ("langsam", 13, 23), ("Rand", 23, 31), ("Brust", 31, 38), ("Arme", 38, 41)]
Tz = np.load(f"{O}/zeiten.npy"); geom.T = [np.array(t) for t in np.load(f"{O}/kamera_T.npy")]; geom.undistort.__defaults__ = (14,)
voll = pickle.load(open(f"{O}/det_voll.pkl", "rb"))
RATE = 0.028   # s je Verarbeitungsschritt live (gemessen ~29 ms)

def hp(a, k=5):
    sm = np.stack([np.convolve(a[:, d], np.ones(k) / k, "same") for d in range(a.shape[1])], 1)
    return (a - sm)[k:-k]

def lauf(mc, beta):
    tr = Tracker(mc, beta); t_next = 0.0; ser = []
    for i, t in enumerate(Tz):
        if t < t_next: continue
        t_next = t + RATE
        out = tr.update(voll[i], t)
        ser.append((t, [None if o is None else (o["pos"].copy(), o["quat"].copy()) for o in out]))
    return ser, tr.Z

for mc, beta in zip(par[::2], par[1::2]):
    ser, Z = lauf(mc, beta); print(f"=== mc={mc} beta={beta}  {Z}")
    for name, a, b in PHASEN:
        zeilen = []
        for s in (0, 1):
            seg = [(t, o[s]) for t, o in ser if a <= t < b]
            ok = [x for x in seg if x[1] is not None]
            if len(ok) < 20: zeilen.append(f"H{s}: zu wenig ({len(ok)}/{len(seg)})"); continue
            P = np.array([x[1][0] for x in ok]); Q = np.array([x[1][1] for x in ok])
            Q = Q * np.sign((Q * Q[0]).sum(1, keepdims=True)); h = hp(Q); mq = np.degrees(2 * np.arccos(np.clip(1 - 0.5 * (h ** 2).sum(1).mean() * 4, -1, 1))) if False else None
            qd = np.stack([np.convolve(Q[:, d], np.ones(5) / 5, "same") for d in range(4)], 1); qd /= np.linalg.norm(qd, axis=1, keepdims=True)
            ang = np.degrees(2 * np.arccos(np.clip(np.abs((Q * qd).sum(1)), 0, 1)))[5:-5]
            sp = np.linalg.norm(np.diff(P, axis=0), axis=1)
            zeilen.append(f"H{s}: gueltig {100*len(ok)/len(seg):3.0f}% Pos {np.sqrt((hp(P)**2).sum(1).mean())*1000:4.1f}mm Winkel {np.sqrt((ang**2).mean()):4.1f}° Spruenge>5cm {int((sp>0.05).sum())}")
        print(f"{name:8s} " + " | ".join(zeilen))

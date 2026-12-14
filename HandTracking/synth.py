"""Synthetischer Pruefstand: feste Haende in der Welt, bewegter Kopf, verrauschte Pixel-Detektionen -> Tracker -> Zittern/Fehler.
synth.py [sigma_px] [Variante: welt|kopf]   (kopf = alter Weg, Filter im Kopfraum)"""
import sys, numpy as np, geom
from tracker import Tracker
from retarget import Retargeter, fk, CHAINS, LM, q2m, m2q
SIG = float(sys.argv[1]) if len(sys.argv) > 1 else 1.5
VAR = sys.argv[2] if len(sys.argv) > 2 else "welt"
MC = float(sys.argv[3]) if len(sys.argv) > 3 else 0.5; BETA = float(sys.argv[4]) if len(sys.argv) > 4 else 4.0
geom.T = [np.array(t) for t in np.load("aufnahmen/roh1/kamera_T.npy")]; geom.undistort.__defaults__ = (14,)
rng = np.random.default_rng(1)

def hand_world(side, w0):
    rt = Retargeter(side); P, _ = fk(rt.par, rt.t, rt.q); L = np.zeros((21, 3))
    for ch, lm in zip(CHAINS, LM):
        for a, b in zip(ch, lm): L[b] = P[a]
    L[0] = P[1]; return L - L[0] + w0

def projiziere(cam, Ph):
    """Punkte im Kopfraum -> Pixel (Fischauge) der Kamera cam."""
    c = geom.cal[str(cam)]; d = (Ph - geom.T[cam][:, 3]) @ geom.T[cam][:, :3]     # in Kamerarichtung (OpenVR-Konvention)
    s = -d[:, 2]; x = d[:, 0] / s; y = -d[:, 1] / s
    xd, yd = geom.distort(np.array(c["p"]), x, y)
    return np.stack([c["cx"] + c["fx"] * xd, c["cy"] + c["fy"] * yd], 1)

def kopf(t):
    yaw = np.radians(30) * np.sin(2 * np.pi * 0.3 * t) if t > 5 else 0.0
    pit = np.radians(10) * np.sin(2 * np.pi * 0.2 * t) if t > 5 else 0.0
    cy, sy, cp, sp = np.cos(yaw), np.sin(yaw), np.cos(pit), np.sin(pit)
    R = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]]) @ np.array([[1, 0, 0], [0, cp, -sp], [0, sp, cp]])
    return R, np.array([0.02 * np.sin(2 * np.pi * 0.25 * t) if t > 5 else 0, 1.6, 0.0])

Wl = hand_world("left", np.array([-0.12, 1.5, -0.4])); Wr = hand_world("right", np.array([0.15, 1.5, -0.4]))   # Welt: Kopf bei y=1.6
tr = Tracker(MC, BETA); t = 0.0; res = {0: [], 1: []}
tru = {0: [], 1: []}
while t < 24:
    R, th = kopf(t)
    found = [[], []]
    for lab, W in (("Left", Wl), ("Right", Wr)):
        off = np.array([0.15 * np.sin(2 * np.pi * 0.5 * (t - 20)) if t > 20 else 0.0, 0, 0]); tru[0 if lab == "Left" else 1].append(W[0] + off)
        Ph = (W + off - th) @ R                                                         # Welt -> Kopf (R^T (W - t))
        for e in (0, 1): found[e].append((lab, projiziere(e, Ph) + rng.normal(0, SIG, (21, 2))))
    out = tr.update(found, t, R, th) if VAR == "welt" else tr.update(found, t)    # kopf: Tracker filtert im Kopfraum (alter Weg)
    if VAR != "welt":   # alter Weg: Ausgabe liegt im Kopfraum -> fuer den Vergleich nach Welt bringen
        out = [None if o is None else dict(o, pos=R @ o["pos"] + th, quat=m2q(R @ q2m(o["quat"]))) for o in out]
    for s in (0, 1): res[s].append((t, out[s]))
    t += 0.028 + rng.uniform(-0.004, 0.004)

def hp(a, k=7):
    sm = np.stack([np.convolve(a[:, d], np.ones(k) / k, "same") for d in range(a.shape[1])], 1); return (a - sm)[k:-k]
for name, a, b in (("Kopf ruhig", 1, 5), ("Kopf dreht", 6, 19), ("Haende bewegt", 20.5, 24)):
    z = []
    for s, W in ((0, Wl), (1, Wr)):
        seg = [(tt, o) for tt, o in res[s] if a <= tt < b]; ok = [o for _, o in seg if o is not None]
        if len(ok) < 30: z.append(f"H{s}: zu wenig"); continue
        P = np.array([o["pos"] for o in ok]); Q = np.array([o["quat"] for o in ok]); Q *= np.sign((Q * Q[0]).sum(1, keepdims=True))
        qm = Q.mean(0); qm /= np.linalg.norm(qm); ang = np.degrees(2 * np.arccos(np.clip(np.abs(Q @ qm), 0, 1)))
        T = np.array([tru[s][i] for i, (tt, o) in enumerate(res[s]) if a <= tt < b and o is not None]); bias = np.mean([o["pos"] - tru[s][i] for i, (tt, o) in enumerate(res[s]) if 1 <= tt < 5 and o is not None], axis=0); fehler = np.sqrt((((P - bias) - T) ** 2).sum(1).mean()) * 1000
        z.append(f"H{s}: Fehler zur Wahrheit {fehler:4.1f}mm | gueltig {100*len(ok)/len(seg):3.0f}% Pos-Streuung {np.sqrt(((P - P.mean(0))**2).sum(1).mean())*1000:5.1f}mm Hochpass {np.sqrt((hp(P)**2).sum(1).mean())*1000:4.1f}mm Winkel-Streuung {np.sqrt((ang**2).mean()):4.1f}°")
    print(f"{name:11s}", " | ".join(z))

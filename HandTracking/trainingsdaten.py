"""Trainingsdaten fuer das Nachtrainieren des Landmarken-Netzes aus eigenen PSVR2-Rohbildern (nur Kamerabilder, bleiben lokal).
Bezeichnung je Auge = die Stereo-Hand des Trackers (beide Augen, zeitlich geglaettet) in dieses Auge projiziert, nicht die Einzelerkennung:
so lernt das Netz dort, wo ein Auge danebenlag, vom anderen. Nur Bilder mit frischer Stereo-Messung und kleinem Strahlabstand.
Aufruf: python trainingsdaten.py MITSCHNITT ROHORDNER ZIELORDNER   (MITSCHNITT z. B. 2026-12-21_142821)
Ergebnis: ZIELORDNER/<MITSCHNITT>.npz mit bild (n,224,224) uint8, punkte (n,21,2) im Ausschnitt, seite (n) 0=links 1=rechts, auge (n), zeit (n) Aufnahmezeit; leer (m,224,224) Ausschnitte ohne Hand, leer_zeit (m)."""
import glob, os, pickle, sys
import cv2, numpy as np
import geom, auge_gpu
from tracker import Tracker, stereo
from retarget import q2m

MAX_GAP = 0.010     # m: Strahlabstand der Live-Erkennung; groesser = ein Auge lag daneben, Bild nicht nehmen

def ausschnitt(g, P):
    """Ausschnitt wie zur Laufzeit (MediaPipe-Rechteck aus den Punkten) -> 224x224-Bild, Punkte darin."""
    return zuschnitt(g, auge_gpu.AugeGPU._folge(P), P)

def zuschnitt(g, roi, P=np.zeros((0, 2))):
    cx, cy, L, a = roi; f = L / 224; c, s = np.cos(a) * f, np.sin(a) * f
    M = np.array([[c, -s, cx - c * 111.5 + s * 111.5], [s, c, cy - s * 111.5 - c * 111.5]])
    b = cv2.warpAffine(g, M, (224, 224), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP)
    return b, (P - M[:, 2]) @ np.linalg.inv(M[:, :2]).T

def main(name, roh, ziel):
    M = [m for m in pickle.load(open(f"aufnahmen/mitschnitt_{name}.pkl", "rb")) if m[3] is not None]
    geom.T = [np.array(t) for t in np.load("aufnahmen/roh1/kamera_T.npy")]
    B = {round(float(os.path.basename(f)[:-4]), 3): f for f in glob.glob(os.path.join(roh, "*.png"))}
    tr = Tracker(); kl = auge_gpu.Kontrast(); X = {k: [] for k in ("bild", "punkte", "seite", "auge", "zeit")}; leer = []; lz = []
    import onnxruntime; alt = onnxruntime.InferenceSession(auge_gpu.HAND); zufall = np.random.default_rng(0)
    for m in M:
        tc, found, _, (R, t) = m[0], m[1], m[2], m[3]; R, t = np.asarray(R), np.asarray(t)
        out = tr.update(found, tc, R, t); f = B.get(round(tc, 3))
        if f is None: continue
        g0 = cv2.imread(f, 0); E = g0.shape[1] // 2
        for e in (0, 1):                     # Gegenbeispiele: Ausschnitte ohne Hand (altes Netz sicher < 0,1), sonst meldet das Netz ueberall Haende
            g = kl.apply(np.ascontiguousarray(g0[:, e * E:(e + 1) * E]))
            for _ in range(2):
                b = zuschnitt(g, (*zufall.uniform(150, 860, 2), zufall.uniform(150, 450), zufall.uniform(-np.pi, np.pi)))[0]
                if alt.run(None, {"input_1": np.repeat(b[None, ..., None], 3, -1).astype(np.float32) / 255})[1].ravel()[0] < 0.1: leer.append(b); lz.append(tc)
        for s, lab in enumerate(("Left", "Right")):
            o = out[s]; a = [p for l, p in found[0] if l == lab]; b = [p for l, p in found[1] if l == lab]
            if o is None or tr.gueltig[s] < tc - 1e-9 or len(a) != 1 or len(b) != 1: continue
            r = stereo(np.asarray(a[0]), np.asarray(b[0]))
            if r is None or r[1] > MAX_GAP: continue
            Ph = (np.asarray(o["lm"]) @ q2m(o["quat"]).T + o["pos"] - t) @ R            # Treiberraum -> Kopfraum
            for e in (0, 1):
                P = geom.projiziere(e, Ph)
                if not (np.isfinite(P).all() and (P > 0).all() and (P < E).all()): continue
                bild, q = ausschnitt(kl.apply(np.ascontiguousarray(g0[:, e * E:(e + 1) * E])), P)
                X["bild"].append(bild); X["punkte"].append(q.astype(np.float32)); X["seite"].append(s); X["auge"].append(e); X["zeit"].append(tc)
    os.makedirs(ziel, exist_ok=True); p = os.path.join(ziel, f"{name}.npz")
    np.savez_compressed(p, leer=np.asarray(leer), leer_zeit=np.asarray(lz), **{k: np.asarray(v) for k, v in X.items()})
    print(f"{len(X['bild'])} Handausschnitte, {len(leer)} ohne Hand aus {len(B)} Rohbildern -> {p}")

if __name__ == "__main__":
    main(*sys.argv[1:4])

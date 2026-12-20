"""Regressionstest Seitenzuordnung (Fehler Schlusstest 2026-12-12: linke Treiber-Hand mit der rechten echten Hand gefuettert ->
Handflaeche/Handruecken vertauscht, Haende an falscher Stelle).
1) Echte Detektionen (Mitschnitt Schlusstest, Aufnahme roh1) neu durch den Tracker, mit Kopf um 90 Grad gedreht (wie im Test:
   Blick entlang Treiber-x). Pruefung kopfposen-unabhaengig ueber die Relativdrehung beider Haende.
2) Synthetisch: Haende kommen gleichzeitig ins Bild, Kopf um 0/90/180/270 Grad gedreht, Labels teils falsch -> Seite muss stimmen.
Aufruf: python test_seiten.py"""
import os, pickle, sys, numpy as np
import geom
from tracker import Tracker, stereo, haendigkeit
from retarget import Retargeter, q2m
geom.T = [np.array(t) for t in np.load("aufnahmen/roh1/kamera_T.npy")]; geom.undistort.__defaults__ = (14,)
L, R = Retargeter("left"), Retargeter("right")
def winkel(A, B): return float(np.degrees(np.arccos(np.clip((np.trace(A.T @ B) - 1) / 2, -1, 1))))
def gier(g): c, s = np.cos(np.radians(g)), np.sin(np.radians(g)); return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])

def echte_daten(pfad, schritt_s=0.0):
    """-> (richtig, vertauscht) je Bild mit beiden Haenden."""
    M = pickle.load(open(pfad, "rb"))
    if not M: return 0, 0, {}                                                         # leerer Mitschnitt (Lauf ohne Bilder)
    if isinstance(M[0], tuple): frames = [(m[0], m[1]) for m in M]                 # Mitschnitt des Dienstes (tc, found, ...)
    else: frames = list(zip(np.load(os.path.join(os.path.dirname(pfad), "zeiten.npy")), M))   # Rohaufnahme: nur Detektionen
    tr = Tracker(); Rk = gier(90); tk = np.array([0.3, 0.1, -0.2]); ok = falsch = 0
    for tc, found in frames:
        out = tr.update(found, tc, Rk, tk)
        if out[0] is None or out[1] is None: continue
        p = {}
        for la, pa in found[0]:
            for lb, pb in found[1]:
                if la == lb and (r := stereo(pa, pb)) is not None: p[la] = r[0]
        if len(p) != 2: continue
        # Wahrheit: Paar mit Label "Left" in beiden Augen und linker 3D-Form (beides unabhaengig bestaetigt) = linke Hand
        if haendigkeit(p["Left"]) > 0 or haendigkeit(p["Right"]) < 0: continue
        w = {k: (v @ Rk.T + tk)[0] for k, v in p.items()}
        d = lambda s, k: np.linalg.norm(out[s]["pos"] - w[k])
        if d(0, "Left") + d(1, "Right") < d(0, "Right") + d(1, "Left"): ok += 1
        else: falsch += 1
    return ok, falsch, tr.Z

def synthetisch():
    """Referenzhaende vor dem Kopf (links x=-0.15, rechts +0.15), projiziert; Kopf in 4 Richtungen; teils falsche Labels."""
    from aufnahmen.overlay_pruefen import projiziere
    from retarget import fk, CHAINS, LM
    def hand(side, w0, Rh):
        rt = Retargeter(side); P, _ = fk(rt.par, rt.t, rt.q); X = np.zeros((21, 3))
        for ch, lm in zip(CHAINS, LM):
            for a, b in zip(ch, lm): X[b] = P[a]
        X[0] = P[1]; return (X - X[0]) @ Rh.T + w0
    Rh = np.array([[1, 0, 0], [0, 0, -1], [0, 1, 0]]) @ np.array([[1, 0, 0], [0, 1, 0], [0, 0, 1]])   # Finger nach vorn-oben
    rng = np.random.default_rng(5); fehler = 0; gesamt = 0
    for g in (0, 90, 180, 270):
        for falsche_labels in (False, True):
            tr = Tracker(); Rk = gier(g); tk = np.array([0.0, 0.0, 0.0])
            Hl = hand("left", np.array([-0.15, -0.25, -0.35]), Rh); Hr = hand("right", np.array([0.15, -0.25, -0.35]), Rh)
            for k in range(30):
                found = [[], []]
                for lab, H in (("Left", Hl), ("Right", Hr)):
                    if falsche_labels and k % 3 == 1: lab = "Right" if lab == "Left" else "Left"   # jedes 3. Bild beide Labels falsch
                    for e in (0, 1): found[e].append((lab, projiziere(e, H) + rng.normal(0, 1.0, (21, 2))))
                out = tr.update(found, 1.0 + k * 0.03, Rk, tk)
                if out[0] is None or out[1] is None: continue
                gesamt += 1
                lk = (out[0]["pos"] - tk) @ Rk; rk = (out[1]["pos"] - tk) @ Rk      # zurueck in den Kopfraum
                if not (lk[0] < 0 < rk[0]): fehler += 1
    return gesamt, fehler

if __name__ == "__main__":
    fail = False
    import glob
    # alle Mitschnitte ab 2026-12-12 (echte Haende); leere (Headset aus, keine Hand bewertbar) werden nur gemeldet
    for pfad in ["aufnahmen/roh1/det_voll.pkl"] + sorted(glob.glob("aufnahmen/mitschnitt_*.pkl")):
        if os.path.exists(pfad):
            ok, falsch, Z = echte_daten(pfad); q = ok / max(ok + falsch, 1)
            if ok + falsch == 0: print(f"Echte Daten {pfad}: keine bewertbaren Bilder - uebersprungen"); continue
            print(f"Echte Daten {pfad}: richtig {ok}, vertauscht {falsch} ({100 * q:.1f} % richtig), Zaehler {Z}")
            fail |= q < 0.97
    g, f = synthetisch(); print(f"Synthetisch (Kopf 0/90/180/270 Grad, falsche Labels): {g} Bilder, Seite falsch {f}")
    fail |= f > 0 or g < 200
    print("ERGEBNIS:", "FEHLGESCHLAGEN" if fail else "BESTANDEN"); sys.exit(1 if fail else 0)

"""Offline-Abnahme (ohne Headset): synthetische Szene mit Wahrheit -> Tracker -> Messwerte gegen die Abnahmekriterien.
Rauschmodell aus aufnahmen/roh1 abgeleitet (Median-Hochpass ~0,9 px, schwere Ausreisser, vertauschte Links/Rechts-Etiketten).
Aufruf: abnahme.py [haende|controller|beide] [Startwert]   Ergebnis: Tabelle + Exitcode 0 (alles bestanden) / 1."""
import sys, numpy as np, geom
from tracker import Tracker
from retarget import Retargeter, fk, CHAINS, LM, q2m, m2q, frame
from steuerung import ControllerKalib, verknuepfe, Gesten

MODI = {"haende": ["haende"], "controller": ["controller"], "beide": ["haende", "controller"]}[sys.argv[1] if len(sys.argv) > 1 else "beide"]
SEED = int(sys.argv[2]) if len(sys.argv) > 2 else 1
geom.T = [np.array(t) for t in np.load("aufnahmen/roh1/kamera_T.npy")]; geom.undistort.__defaults__ = (14,)
REAKTION = 0.3   # s: Gesten-/Fingerwerte gelten nach Posenwechsel erst ab dieser Reaktionszeit
SIG, SIG_HAND, P_AUSR, SIG_AUSR, P_MISS, P_FLIP = 1.0, 0.5, 0.03, 4.0, 0.02, 0.05

# ---------- Wahrheit: Handskelett aus der Referenzhand, Finger beugbar ----------
REF = {s: Retargeter(s) for s in ("left", "right")}
from handposen import rest_lm, drehe, beuge, pinch_pose   # gemeinsam mit handmodell.py / dienst.py
POSEN = {"offen": [(0, 0, 0)] * 5, "faust": [(0.3, 0.4, 0.3)] + [(1.3, 1.5, 1.0)] * 4,
         "zeigen": [(0.3, 0.4, 0.3), (0, 0, 0)] + [(1.3, 1.5, 1.0)] * 3, "halb": [(-0.2, 0, 0)] + [(0.7, 0.8, 0.5)] * 4,
         "einzeln": [(0, 0, 0), (0, 0, 0), (0.9, 1.0, 0.6), (0, 0, 0), (0.9, 1.0, 0.6)]}

def rot(yaw, pit, rol=0.0):
    cy, sy, cp, sp, cr, sr = np.cos(yaw), np.sin(yaw), np.cos(pit), np.sin(pit), np.cos(rol), np.sin(rol)
    return np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]]) @ np.array([[1, 0, 0], [0, cp, -sp], [0, sp, cp]]) @ np.array([[cr, -sr, 0], [sr, cr, 0], [0, 0, 1]])

# Szene: (Name, Start, Ende). Kopf ruhig/bewegt, Haende ruhig/bewegt, Fingerposen, Verdeckung.
PH = [("ruhig", 1, 8), ("kopf", 9, 19), ("bewegt", 20, 28), ("finger", 29, 44), ("verdeckt", 45, 49), ("zurueck", 49, 53)]
def kopf(t):
    if not 9 <= t < 28: return np.eye(3), np.array([0, 1.6, 0])
    return rot(np.radians(30) * np.sin(2 * np.pi * 0.3 * t), np.radians(10) * np.sin(2 * np.pi * 0.2 * t)), np.array([0.03 * np.sin(2 * np.pi * 0.25 * t), 1.6, 0.0])
def hand_wahr(s, t):
    """-> (Pose-Name, Handgelenk-Weltlage R, p, 21 Weltpunkte)"""
    side = ("left", "right")[s]; base = np.array([(-0.13, 0.15)[s], 1.45, -0.38])
    R = rot(0, np.radians(-50), np.radians((20, -20)[s]))      # Handflaeche nach unten/vorn
    if 20 <= t < 28:
        u = t - 20; env = min(1.0, u / 0.5, (8 - u) / 0.5) ** 2          # weich ein-/ausblenden (Wahrheit ohne Spruenge)
        base = base + env * np.array([0.12 * np.sin(2 * np.pi * 0.5 * u), 0.06 * np.sin(2 * np.pi * 0.7 * u), 0.05 * np.sin(2 * np.pi * 0.4 * u)])
        R = rot(env * np.radians(25) * np.sin(2 * np.pi * 0.4 * u), np.radians(-50), np.radians((20, -20)[s]))
    name = "offen"
    if 29 <= t < 44:
        name = ["offen", "pinch", "faust", "pinch", "zeigen", "pinch", "halb", "einzeln"][int((t - 29) // 1.875)]
    L = pinch_pose(side) if name == "pinch" else beuge(side, POSEN[name])
    return name, R, base, (L - L[0]) @ R.T + base

def projiziere(cam, Ph):
    c = geom.cal[str(cam)]; d = (Ph - geom.T[cam][:, 3]) @ geom.T[cam][:, :3]
    s = -d[:, 2]; x = d[:, 0] / s; y = -d[:, 1] / s
    xd, yd = geom.distort(np.array(c["p"]), x, y)
    return np.stack([c["cx"] + c["fx"] * xd, c["cy"] + c["fy"] * yd], 1)

def bone_dirs(out_quat, ql, side):
    """Weltrichtungen der 15 Fingerglieder aus Ausgabe (Handgelenk-Drehung + Knochen)."""
    rt = REF[side]; P, _ = fk(rt.par, rt.t, ql); R = q2m(out_quat); d = []
    for ch in CHAINS:
        for k in range(1, len(ch) - 1):
            v = R @ (P[ch[k + 1]] - P[ch[k]]); d.append(v / np.linalg.norm(v))
    return np.array(d)
def lm_dirs(L, side):
    d = []
    for f, lm in enumerate(LM):
        for k in range(1, len(lm) - 1):
            v = L[lm[k + 1]] - L[lm[k]]; d.append(v / np.linalg.norm(v))
    return np.array(d)

def lauf(modus, seed):
    rng = np.random.default_rng(seed); tr = Tracker(); kal = [ControllerKalib(), ControllerKalib()]
    t, rows = 0.0, []
    while t < 53:
        Rk, tk = kopf(t); found = [[], []]; wahr = []
        for s in (0, 1):
            name, Rw, pw, W = hand_wahr(s, t); wahr.append((name, Rw, pw, W))
            if 45 <= t < 49 and s == 1: continue                     # rechte Hand verdeckt / ausserhalb der Kamera
            Ph = (W - tk) @ Rk; flip = rng.random() < P_FLIP
            lab = ("Left", "Right")[s if not flip else 1 - s]
            for e in (0, 1):
                if rng.random() < P_MISS: continue
                sig = SIG_AUSR if rng.random() < P_AUSR else SIG
                found[e].append((lab, projiziere(e, Ph) + rng.normal(0, sig, (21, 2)) + rng.normal(0, SIG_HAND, 2)))
        for e in (0, 1): rng.shuffle(found[e])
        out = tr.update(found, t, Rk, tk)
        res = []
        for s in (0, 1):
            o = out[s]; name, Rw, pw, W = wahr[s]
            if modus == "controller":   # Controller am Handgelenk: feste, unbekannte Befestigung + Tracking-Rauschen
                Rm = rot(0.4, -0.2, 0.3); pm = np.array([0.0, 0.03, 0.06])          # Handgelenk im Controllerraum (Wahrheit)
                Rc = Rw @ Rm.T @ rot(*rng.normal(0, np.radians(0.05), 3)); pc = pw - Rc @ pm + rng.normal(0, 0.0002, 3)
                if o is not None: kal[s].lerne(Rc, pc, o, Rk)
                o2 = verknuepfe(Rc, pc, kal[s], o)
                o = o2
            res.append(o)
        rows.append((t, wahr, res))
        t += 0.028 + rng.uniform(-0.004, 0.004)
    return rows

def winkel(qa, qb): return np.degrees(2 * np.arccos(np.clip(abs(float(np.dot(qa, qb))), 0, 1)))

def auswerten(rows, modus):
    m = {}
    def seg(a, b): return [r for r in rows if a <= r[0] < b]
    zit, ges = {}, {}
    def gl(A, k=9): return np.stack([np.convolve(A[:, d], np.ones(k) / k, "same") for d in range(A.shape[1])], 1)
    for name, a, b in (("ruhig", 1, 8), ("kopf", 9, 19)):
        pz, wz, pg, wg = [], [], [], []
        for s in (0, 1):
            ok = [r[2][s] for r in seg(a, b) if r[2][s] is not None]
            P = np.array([o["pos"] for o in ok]); Q = np.array([o["quat"] for o in ok]); Q *= np.sign(Q @ Q[0])[:, None]
            qm = Q.mean(0); qm /= np.linalg.norm(qm)
            Qs = gl(Q); Qs /= np.linalg.norm(Qs, axis=1, keepdims=True)
            # Zittern = Abweichung vom gleitenden Mittel ueber 9 Bilder (~0,25 s); Streuung = Abweichung vom Gesamtmittel (Drift inklusive)
            pz.append(np.sqrt((((P - gl(P))[5:-5]) ** 2).sum(1).mean()) * 1000); wz.append(np.sqrt(np.mean([winkel(q, qs) ** 2 for q, qs in zip(Q[5:-5], Qs[5:-5])])))
            pg.append(np.sqrt(((P - P.mean(0)) ** 2).sum(1).mean()) * 1000); wg.append(np.sqrt(np.mean([winkel(q, qm) ** 2 for q in Q])))
        zit[name] = (max(pz), max(wz)); ges[name] = (max(pg), max(wg))
    m["Zittern ruhig Position"] = (zit["ruhig"][0], "mm", zit["ruhig"][0] < 2.0)
    m["Zittern ruhig Drehung"] = (zit["ruhig"][1], "°", zit["ruhig"][1] < 1.0)
    fak = max(zit["kopf"][0] / max(zit["ruhig"][0], 0.3), zit["kopf"][1] / max(zit["ruhig"][1], 0.15))
    m["Zittern Kopfbewegung / ruhig"] = (fak, "x", fak <= 1.5)
    m["  info: Streuung inkl. Drift ruhig Pos"] = (ges["ruhig"][0], "mm", True); m["  info: Streuung inkl. Drift ruhig Dreh"] = (ges["ruhig"][1], "°", True)
    m["  info: Streuung inkl. Drift Kopf Pos"] = (ges["kopf"][0], "mm", True); m["  info: Streuung inkl. Drift Kopf Dreh"] = (ges["kopf"][1], "°", True)
    for s in (0, 1):   # Nachlauf bei bewegten Haenden (Information): Fehler zur Wahrheit, statischer Versatz abgezogen
        bias = np.mean([r[2][s]["pos"] - r[1][s][2] for r in seg(1, 8) if r[2][s] is not None], axis=0)
        e = [np.linalg.norm(r[2][s]["pos"] - bias - r[1][s][2]) * 1000 for r in seg(20.5, 27.5) if r[2][s] is not None]
        m[f"  info: Nachlauf bewegt H{s} (RMS)"] = (float(np.sqrt(np.mean(np.square(e)))), "mm", True)
    spr, aus, luecke, n = 0, 0, 0.0, 0
    for s in (0, 1):
        prev = None; last_ok = None
        for t, wahr, res in rows:
            if 45 <= t < 49.25 and s == 1 and modus == "haende": prev = None; last_ok = t; continue   # verdeckt: Verschwinden erlaubt
            o = res[s]; n += 1
            if o is None: aus += 1
            else:
                if last_ok is not None: luecke = max(luecke, t - last_ok)
                last_ok = t
                if prev is not None:
                    d = np.linalg.norm((o["pos"] - prev[0]) - (wahr[s][2] - prev[1]))
                    spr += d > 0.03
                prev = (o["pos"], wahr[s][2])
    m["Spruenge > 3 cm"] = (spr, "", spr == 0)
    m["Aussetzer Anteil"] = (100 * aus / n, "%", aus / n < 0.01)
    m["Laengster Aussetzer"] = (luecke, "s", luecke <= 0.2)
    pin = [(r[2][s], r[1][s][0]) for r in seg(29, 44) for s in (0, 1) if (r[0] - 29) % 1.875 >= REAKTION]
    pin = [(o, nm) for o, nm in pin if r_ok(o)]
    tp = [o["pinch"] > 0.85 for o, nm in pin if nm == "pinch"]; fp = [o["pinch"] > 0.85 for o, nm in pin if nm in ("offen", "halb", "zeigen", "einzeln")]
    m["Pinch erkannt"] = (100 * np.mean(tp), "%", np.mean(tp) > 0.95)
    m["Pinch Fehlausloesung"] = (100 * np.mean(fp), "%", np.mean(fp) < 0.02)
    gr = [r[2][s]["grip"] > 0.85 for r in seg(29, 44) for s in (0, 1) if r_ok(r[2][s]) and r[1][s][0] == "faust" and (r[0] - 29) % 1.875 >= REAKTION]
    m["Faust erkannt"] = (100 * np.mean(gr), "%", np.mean(gr) > 0.95)
    fe = []
    for t, wahr, res in seg(29, 44):
        if (t - 29) % 1.875 < REAKTION: continue                # Reaktionszeit nach Posenwechsel auslassen
        for s in (0, 1):
            o = res[s]
            if not r_ok(o): continue
            side = ("left", "right")[s]; dw = lm_dirs(wahr[s][3], side); do = bone_dirs(o["quat"], o["bone_quat"], side)
            fe.append(np.degrees(np.arccos(np.clip((dw * do).sum(1), -1, 1))))
    fe = np.array(fe); fmax = max(np.sqrt((fe[:, k] ** 2).mean()) for k in range(fe.shape[1]))
    m["Einzelfinger-Fehler (RMS, schlechtestes Glied)"] = (fmax, "°", fmax < 15)
    ende = [r[2][1] for r in rows if r[0] >= 49.25]
    weg = sum(o is None for o in ende)
    m["Hand wieder da nach Verdeckung (Aussetzer)"] = (weg, "Bilder", weg == 0)
    if modus == "controller":
        verd = [r[2][1] for r in seg(45, 49)]
        m["Hand bleibt bei Verdeckung (Controller)"] = (100 * np.mean([o is not None for o in verd]), "%", all(o is not None for o in verd))
    return m
def r_ok(o): return o is not None and "bone_quat" in o

if __name__ == "__main__":
    alles = True
    for modus in MODI:
        print(f"=== Modus {modus} (Startwert {SEED}) ===")
        for k, (v, e, ok) in auswerten(lauf(modus, SEED), modus).items():
            alles &= bool(ok); print(f"  {'OK ' if ok else 'XX '} {k:48s} {v:8.2f} {e}")
    print("ERGEBNIS:", "BESTANDEN" if alles else "NICHT BESTANDEN"); sys.exit(0 if alles else 1)

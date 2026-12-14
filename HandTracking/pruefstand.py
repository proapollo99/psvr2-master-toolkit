"""Virtueller Pruefstand: eigene virtuelle Haende (CC0-Netz, bekannte Lage) werden in beide Fischaugen-Kamerabilder gerendert
und laufen durch die ECHTE Kette (MediaPipe je Auge -> Stereo -> Tracker -> Retarget). Verglichen wird mit der Wahrheit:
  - Seite (linke Hand auf linker Spur), Lage des Handgelenks, Drehung (Vorder-/Rueckseite, oben/unten, links/rechts),
  - Spiegelung/Umklappen (Drehfehler > 90 Grad), Aussetzer, Verhalten am unteren Bildrand.
Aufruf:  python pruefstand.py [szene ...] [--video]      (ohne Szene: alle)   --video schreibt aufnahmen/pruefstand_<szene>.mp4"""
import argparse, os, sys, time, cv2, numpy as np
HIER = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HIER)
import geom, handposen, cc0hand
from retarget import Retargeter
from tracker import Tracker

geom.T = [np.array(t) for t in np.load(os.path.join(HIER, "aufnahmen", "roh1", "kamera_T.npy"))]
E = 1016; FPS = 30.0; RAND_SIGMA = 5.0   # px Rauschen der Punkte am unteren Rand (MediaPipe dort unsicher)

# ---------------- Geometrie ----------------
def rot(ax, ang):
    ax = np.asarray(ax, float); ax = ax / np.linalg.norm(ax); K = np.array([[0, -ax[2], ax[1]], [ax[2], 0, -ax[0]], [-ax[1], ax[0], 0]])
    return np.eye(3) + np.sin(ang) * K + (1 - np.cos(ang)) * K @ K

def im_bild(e, px):
    """Pixel liegt im runden Fischaugen-Bildkreis (Radius 490 px um die Bildmitte; ausserhalb ist das Kamerabild schwarz)."""
    c = geom.cal[str(e)]; return np.hypot(px[:, 0] - c["cx"], px[:, 1] - c["cy"]) < 490

def projiziere(e, X):
    """Kopfraum-Punkte (N,3) -> Pixel (N,2) im Auge e, Tiefe (N,) (>0 = vor der Kamera)."""
    c = geom.cal[str(e)]; T = geom.T[e]; Xc = (X - T[:, 3]) @ T[:, :3]
    z = -Xc[:, 2]; zs = np.where(z > 1e-4, z, 1e-4)
    xd, yd = geom.distort(np.array(c["p"]), Xc[:, 0] / zs, -Xc[:, 1] / zs)
    return np.stack([xd * c["fx"] + c["cx"], yd * c["fy"] + c["cy"]], 1), z

class Handrahmen:
    """Ruheraum einer Seite: Fingerrichtung f und Handflaechen-Normale n (zeigt aus der Handflaeche heraus)."""
    def __init__(self, seite):
        rt = Retargeter(seite); L = handposen.rest_lm(seite) - rt.Pr[1]; self.L0 = L
        namen = [n for n, _ in handposen.VARIANTEN]; F = handposen.VARIANTEN[namen.index("faust")][1](seite) - rt.Pr[1]
        f = L[9] - L[0]; f /= np.linalg.norm(f); n = np.cross(L[5] - L[0], L[17] - L[0]); n -= f * (n @ f); n /= np.linalg.norm(n)
        if n @ (F[[8, 12, 16, 20]].mean(0) - L[[8, 12, 16, 20]].mean(0)) < 0: n = -n     # Finger beugen sich zur Handflaeche
        self.f, self.n = f, n; self.B = np.stack([f, n, np.cross(f, n)], 1)                 # Ruhe-Basis (Spalten)

    def R(self, finger, handflaeche):
        """Drehung Ruheraum -> Kopfraum, so dass Finger in Richtung 'finger' zeigen und die Handflaeche nach 'handflaeche'."""
        f = np.asarray(finger, float); f /= np.linalg.norm(f); n = np.asarray(handflaeche, float); n = n - f * (n @ f); n /= np.linalg.norm(n)
        return np.stack([f, n, np.cross(f, n)], 1) @ self.B.T

RAHMEN = {s: None for s in ("left", "right")}
def rahmen(seite):
    if RAHMEN[seite] is None: RAHMEN[seite] = Handrahmen(seite)
    return RAHMEN[seite]

ELLBOGEN = {"left": np.array([-0.22, -0.50, -0.12]), "right": np.array([0.22, -0.50, -0.12])}   # Kopfraum
def unterarm(seite, R, p, n=16, ringe=8):
    """Kegelstumpf vom Handgelenk zum Ellbogen (echte Haende haben einen Arm; MediaPipe erwartet ihn). Kopfraum."""
    hr = rahmen(seite); el = ELLBOGEN[seite]; a = el - p; L = np.linalg.norm(a)
    if L < 0.08: el = p - R @ hr.f * 0.25; a = el - p; L = 0.25
    a /= L; nn = R @ hr.n; nn = nn - a * (nn @ a)
    nn = nn / np.linalg.norm(nn) if np.linalg.norm(nn) > 1e-3 else np.cross(a, [0, 1, 0]) / np.linalg.norm(np.cross(a, [0, 1, 0])); q = np.cross(a, nn); V = []
    for i in range(ringe + 1):
        u = i / ringe; r1, r2 = 0.027 + 0.016 * u, 0.019 + 0.013 * u          # breit x flach
        for k in range(n):
            w = 2 * np.pi * k / n; V.append(p + a * (0.012 + (L - 0.012) * u) + q * r1 * np.cos(w) + nn * r2 * np.sin(w))
    F = []
    for i in range(ringe):
        for k in range(n):
            a_, b, c, d = i * n + k, i * n + (k + 1) % n, (i + 1) * n + k, (i + 1) * n + (k + 1) % n; F += [(a_, c, b), (b, c, d)]
    return np.array(V), np.array(F)

# ---------------- Renderer ----------------
class Renderer:
    """Dreiecks-ID-Puffer (Maler-Algorithmus, fern zuerst), dann je Pixel baryzentrisch: glatte Normalen, Hauttextur (CC0),
    Licht = IR-Strahler an der Kamera (Lambert + etwas Umgebung), Helligkeit faellt mit dem Abstand. Fischauge exakt je Ecke."""
    def __init__(self, hintergrund):
        self.hg = hintergrund; self.netz = {}
        tx = cv2.imread(os.path.join(cc0hand.QUELLE, cc0hand.TEXTUR["hell"]), cv2.IMREAD_GRAYSCALE).astype(np.float32) / 255
        self.tex = 0.75 + 0.25 * tx / max(float(np.median(tx)), 1e-3)                    # Albedo um 1, Naegel/Falten leicht sichtbar
    def netz_fuer(self, seite, variante):
        k = (seite, variante)
        if k not in self.netz:
            h = cc0hand.hand(seite); T = handposen.VARIANTEN[variante][1](seite) - h.rt.Pr[1]
            self.netz[k] = (h.pose(T, 1.0), h.F, h.UVc, T)
        return self.netz[k]
    def bild(self, haende, rauschen=None):
        """haende = [(seite, R, p, variante), ...] -> (2 Graubilder E x E, wahre 21 Punkte je Hand im Kopfraum)"""
        teile = []; wahr = []
        for seite, R, p, var in haende:
            V, F, UVc, T = self.netz_fuer(seite, var); W = V @ R.T + p; wahr.append(T @ R.T + p); teile.append((W, F, UVc))
            Va, Fa = unterarm(seite, R, p); teile.append((Va, Fa, None))
        Wall = []; Fall = []; UVall = []; Nall = []; off = 0
        for W, F, UVc in teile:
            Wall.append(W); Fall.append(F + off); off += len(W); Nall.append(cc0hand.normalen(W, F))
            UVall.append(UVc if UVc is not None else np.full((len(F), 3, 2), -1.0))
        W = np.vstack(Wall); F = np.vstack(Fall); UV = np.vstack(UVall); N = np.vstack(Nall)
        bilder = []
        for e in (0, 1):
            px, z = projiziere(e, W); o = geom.T[e][:, 3]; P3 = px[F]
            d = np.linalg.norm(W[F].mean(1) - o, axis=1)
            ok = (z[F].min(1) > 0.03) & (np.abs(P3).max((1, 2)) < 3 * E)
            idb = np.full((E, E), -1, np.int32)
            for i in np.nonzero(ok)[0][np.argsort(-d[ok])]: cv2.fillConvexPoly(idb, np.round(P3[i]).astype(np.int32), int(i))
            idf = idb.astype(np.float32); loch = (cv2.morphologyEx((idb >= 0).astype(np.uint8), cv2.MORPH_CLOSE, np.ones((3, 3), np.uint8)) > 0) & (idb < 0)
            if loch.any(): idb[loch] = cv2.dilate(idf, np.ones((3, 3), np.uint8))[loch].astype(np.int32)   # Rasterluecken zwischen Dreiecken
            ys, xs = np.nonzero(idb >= 0); img = self.hg[e].astype(np.float32).copy()
            if len(ys):
                tri = idb[ys, xs]; A, B, C = P3[tri, 0], P3[tri, 1], P3[tri, 2]; q = np.stack([xs, ys], 1).astype(float)
                v0, v1, v2 = B - A, C - A, q - A; den = v0[:, 0] * v1[:, 1] - v1[:, 0] * v0[:, 1]; den = np.where(np.abs(den) < 1e-9, 1e-9, den)
                b1 = np.clip((v2[:, 0] * v1[:, 1] - v1[:, 0] * v2[:, 1]) / den, 0, 1); b2 = np.clip((v0[:, 0] * v2[:, 1] - v2[:, 0] * v0[:, 1]) / den, 0, 1)
                b0 = np.clip(1 - b1 - b2, 0, 1); bw = np.stack([b0, b1, b2], 1)
                Xp = (W[F[tri]] * bw[:, :, None]).sum(1); Np = (N[F[tri]] * bw[:, :, None]).sum(1); Np /= np.linalg.norm(Np, axis=1, keepdims=True) + 1e-12
                zu = o - Xp; dist = np.linalg.norm(zu, axis=1); zu /= dist[:, None]
                Fn = np.cross(B3 := W[F[tri, 1]] - W[F[tri, 0]], W[F[tri, 2]] - W[F[tri, 0]]); Fn /= np.linalg.norm(Fn, axis=1, keepdims=True) + 1e-12
                schlecht = np.abs((Np * Fn).sum(1)) < 0.6                                  # Ecken-Normale unzuverlaessig (Naht/Wicklung) -> Flaechennormale
                Np[schlecht] = Fn[schlecht]
                cosw = np.abs((Np * zu).sum(1)); uv = (UV[tri] * bw[:, :, None]).sum(1)
                alb = np.ones(len(tri)); m = uv[:, 0] >= 0
                if m.any():
                    th, tw = self.tex.shape; alb[m] = self.tex[np.clip((uv[m, 1] % 1) * th, 0, th - 1).astype(int), np.clip((uv[m, 0] % 1) * tw, 0, tw - 1).astype(int)]
                hell = 255 * alb * (0.30 + 0.70 * cosw) * np.clip((0.36 / dist) ** 1.5, 0.45, 1.4) * 0.85
                img[ys, xs] = np.clip(hell, 0, 255)
                maske = (idb >= 0).astype(np.uint8); rand = cv2.dilate(maske, None) - cv2.erode(maske, None)
                weich = cv2.GaussianBlur(img, (3, 3), 0.7); img = np.where(rand > 0, weich, img)
            img = cv2.GaussianBlur(img, (3, 3), 0.5)
            if rauschen is not None: img = img + rauschen.normal(0, 3, img.shape)
            bilder.append(np.clip(img, 0, 255).astype(np.uint8))
        return bilder, wahr

# ---------------- Szenen: Folge von Bildern [(seite, R, p, variante), ...] ----------------
VOR = np.array([0, 0, -1.0]); OBEN = np.array([0, 1.0, 0]); RECHTS = np.array([1.0, 0, 0])
def pos(seite, x=0.13, y=-0.17, z=-0.42): return np.array([x if seite == "right" else -x, y, z])
V_OFFEN, V_ENTSP, V_FAUST, V_ZEIGEN = 1, 0, 2, 3

def orientierungen(seite):
    """Benannte Grundlagen (Finger, Handflaeche) im Kopfraum. Je Lage 40 Bilder halten, dazwischen 20 Bilder weich drehen."""
    aussen = RECHTS if seite == "right" else -RECHTS
    return [("Handflaeche zum Gesicht, Finger oben", OBEN, -VOR), ("Handrueckseite zum Gesicht, Finger oben", OBEN, VOR),
            ("Handflaeche nach unten, Finger vorn", VOR, -OBEN), ("Handflaeche nach oben, Finger vorn", VOR, OBEN),
            ("Finger nach innen, Handflaeche unten", -aussen, -OBEN), ("Finger nach aussen, Handflaeche unten", aussen, -OBEN),
            ("Finger nach unten, Handflaeche zum Gesicht", -OBEN, -VOR), ("Handflaeche zur Mitte, Finger vorn", VOR, -aussen)]

def slerp_R(R0, R1, u):
    """Kuerzester Drehweg R0 -> R1 (Achse-Winkel der Relativdrehung)."""
    D = R1 @ R0.T; w = np.arccos(np.clip((np.trace(D) - 1) / 2, -1, 1))
    if w < 1e-6: return R1.copy()
    ax = np.array([D[2, 1] - D[1, 2], D[0, 2] - D[2, 0], D[1, 0] - D[0, 1]])
    if np.linalg.norm(ax) < 1e-6:                                                   # 180 Grad: Achse aus D + I
        M = (D + np.eye(3)) / 2; ax = M[:, np.argmax(np.diag(M))]
    return rot(ax, w * u) @ R0

def szene_orientierung(seite):
    hr = rahmen(seite); L = orientierungen(seite); folge = []; R_alt = None
    for name, f, n in L:
        R = hr.R(f, n)
        if R_alt is not None:
            for k in range(20): folge.append(([(seite, slerp_R(R_alt, R, (k + 1) / 20), pos(seite), V_ENTSP)], "Uebergang"))
        folge += [([(seite, R, pos(seite), V_ENTSP)], name)] * 40; R_alt = R
    return folge

def szene_rolle(seite):
    """Unterarm-Drehung: Finger vorn, Handflaeche dreht einmal ganz herum (360 Grad, 180 Bilder)."""
    hr = rahmen(seite); folge = []
    for k in range(180):
        a = 2 * np.pi * k / 180; n = -OBEN * np.cos(a) + RECHTS * np.sin(a)
        folge.append(([(seite, hr.R(VOR + 0.3 * OBEN, n), pos(seite), V_OFFEN)], f"Rolle {np.degrees(a):.0f}"))
    return folge

def szene_rand(seite):
    """Hand faehrt langsam nach unten aus dem Sichtfeld und wieder herein (Handflaeche unten, Finger vorn)."""
    hr = rahmen(seite); R = hr.R(VOR, -OBEN); folge = []
    us = list(np.linspace(0, 1, 150)) + [1.0] * 30 + list(np.linspace(1, 0, 150))                # runter + zum Koerper, warten, zurueck
    for u in us:
        y, z = -0.15 - 0.90 * u, -0.38 + 0.60 * u; folge.append(([(seite, R, pos(seite, x=0.13 + 0.08 * u, y=y, z=z), V_ENTSP)], f"y={y:.2f} z={z:.2f}"))
    return folge

def szene_beide():
    """Beide Haende gleichzeitig, dann kreuzen (rechte Hand nach links und zurueck), mit Faust/Zeigen."""
    folge = []; Rl = rahmen("left").R(OBEN + 0.3 * VOR, VOR); Rr = rahmen("right").R(OBEN + 0.3 * VOR, VOR)   # Handruecken zum Gesicht, Finger oben
    for k in range(240):
        u = np.sin(np.pi * k / 240); xr = 0.13 - 0.30 * u; zr = -0.42 + 0.06 * u
        var_r = V_FAUST if 60 <= k < 100 else V_ZEIGEN if 140 <= k < 180 else V_ENTSP
        folge.append(([("left", Rl, pos("left"), V_ENTSP), ("right", Rr, np.array([xr, -0.15, zr]), var_r)], "kreuzen" if abs(xr + 0.13) < 0.12 else "beide"))
    return folge

SZENEN = {"orient_rechts": lambda: szene_orientierung("right"), "orient_links": lambda: szene_orientierung("left"),
          "rolle_rechts": lambda: szene_rolle("right"), "rolle_links": lambda: szene_rolle("left"),
          "rand_rechts": lambda: szene_rand("right"), "rand_links": lambda: szene_rand("left"), "beide": szene_beide}

# ---------------- Auswertung ----------------
def drehwinkel(Ra, Rb): return float(np.degrees(np.arccos(np.clip((np.trace(Ra.T @ Rb) - 1) / 2, -1, 1))))

def punkte_detektor(haende, wahr, rng, flip=0.0):
    """Ersatz fuer MediaPipe: wahre Punkte ins Auge projiziert, Rauschen 1,5 px (am unteren Rand 5 px), Hand gilt als erkannt,
    wenn >= 60 % der Punkte im Bild liegen. flip = Wahrscheinlichkeit je Bild und Auge, dass das Label falsch ist."""
    found = [[], []]
    for e in (0, 1):
        for (seite, R, p, var), W in zip(haende, wahr):
            px, z = projiziere(e, W)
            if (z <= 0.03).any(): continue
            drin = im_bild(e, px)
            if drin.mean() < 0.6: continue
            sig = RAND_SIGMA if px[:, 1].max() > 0.85 * E or not drin.all() else 1.5
            lab = "Right" if seite == "right" else "Left"
            if rng.random() < flip: lab = "Left" if lab == "Right" else "Right"
            found[e].append((lab, px + rng.normal(0, sig, px.shape)))
        rng.shuffle(found[e])
    return found

def lauf(name, folge, video=False, quelle="bild", flip=0.0):
    from dienst import Auge
    from retarget import q2m
    hg = hintergrund(); ren = Renderer(hg); rng = np.random.default_rng(1)
    augen = [Auge(E, E), Auge(E, E)] if quelle == "bild" else None; tr = Tracker(); erg = []; vw = None
    for i, (haende, info) in enumerate(folge):
        tc = 100.0 + i / FPS
        if quelle == "bild" or video: bilder, wahr = ren.bild(haende, rng)
        else: wahr = [T @ R.T + p for (s_, R, p, v_), T in ((h, ren.netz_fuer(h[0], h[3])[3]) for h in haende)]
        found = [augen[e].run(bilder[e], int(tc * 1000)) for e in (0, 1)] if quelle == "bild" else punkte_detektor(haende, wahr, rng, flip)
        out = tr.update(found, tc, np.eye(3), np.zeros(3))
        for (seite, R, p, var), W in zip(haende, wahr):
            s = 0 if seite == "left" else 1; o = out[s]; frisch = o is not None and tr.gueltig[s] >= tc - 1e-9
            sichtbar = [bool(im_bild(e, projiziere(e, W)[0]).mean() > 0.6 and (projiziere(e, W)[1] > 0.03).all()) for e in (0, 1)]
            from tracker import RAND_Y
            randzone = any(bool((projiziere(e, W[[0, 1, 5, 9, 13, 17]])[0][:, 1] > RAND_Y).any()) for e in (0, 1))
            r = dict(i=i, info=info, seite=seite, sichtbar=sichtbar, randzone=randzone, erkannt=[sum(1 for _ in found[e]) for e in (0, 1)], frisch=frisch, aus=o is not None)
            if o is not None:
                r["lage_mm"] = float(np.linalg.norm(o["pos"] - p) * 1000); r["dreh"] = drehwinkel(R, q2m(o["quat"]))
                v = p / np.linalg.norm(p); f_ = o["pos"] - p
                r["seitlich_mm"] = float(np.linalg.norm(f_ - (f_ @ v) * v) * 1000)   # quer zur Blickrichtung (das sieht man; Tiefe aendert nur die Groesse)
                andere = out[1 - s]
                r["vertauscht"] = bool(andere is not None and np.linalg.norm(andere["pos"] - p) < np.linalg.norm(o["pos"] - p) - 0.03)
            erg.append(r)
        if video:
            if vw is None: vw = cv2.VideoWriter(os.path.join(HIER, "aufnahmen", f"pruefstand_{name}.mp4"), cv2.VideoWriter_fourcc(*"mp4v"), FPS, (E, E // 2))
            from aufzeichnung import kamerabild
            b = kamerabild(np.hstack(bilder), E, found, f"{name} {i} {info}")
            for s, o in enumerate(out):
                if o is None: continue
                for e in (0, 1):
                    q = projiziere(e, (q2m(o["quat"]) @ rahmen(("left", "right")[s]).L0.T).T + o["pos"])[0] * 0.5 + [e * E * 0.5, 0]
                    for a, c in ((0, 9), (0, 5), (0, 17), (5, 17)): cv2.line(b, tuple(q[a].astype(int)), tuple(q[c].astype(int)), (0, 255, 0), 1)
                    nrm = (q2m(o["quat"]) @ rahmen(("left", "right")[s]).n) * 0.06 + o["pos"]
                    a0 = projiziere(e, o["pos"][None])[0][0] * 0.5 + [e * E * 0.5, 0]; a1 = projiziere(e, nrm[None])[0][0] * 0.5 + [e * E * 0.5, 0]
                    cv2.arrowedLine(b, tuple(a0.astype(int)), tuple(a1.astype(int)), (0, 0, 255), 2)   # rot = Handflaechen-Normale (Ausgabe)
            vw.write(b)
    if vw is not None: vw.release()
    return erg

_HG = None
def hintergrund():
    """Echter Kamera-Hintergrund (Raum aus roh1, Bild 2440: keine Hand erkannt), sonst Grau."""
    global _HG
    if _HG is None:
        try:
            a = np.load(os.path.join(HIER, "aufnahmen", "roh1", "a_bilder.npy"), mmap_mode="r"); g = np.array(a[2440])   # Bild ohne Haende
            _HG = [np.ascontiguousarray(g[:, :E]), np.ascontiguousarray(g[:, E:])]
        except Exception: _HG = [np.full((E, E), 30, np.uint8)] * 2
    return _HG

def bewerte(name, erg, quelle="punkte"):
    """-> (Zeilen fuer den Bericht, bestanden?). Bei quelle 'bild' zaehlen nur Bilder, in denen MediaPipe etwas fand."""
    sicht = [r for r in erg if all(r["sichtbar"]) and (quelle == "punkte" or sum(r["erkannt"]) > 0)]; aus = [r for r in sicht if r["aus"]]
    zeilen = []; ok = True
    abd = len(aus) / max(len(sicht), 1) * 100
    kern = [r for r in sicht if not r["randzone"]]; abd_kern = sum(1 for r in kern if r["aus"]) / max(len(kern), 1) * 100
    dreh = np.array([r["dreh"] for r in aus if "dreh" in r]) if aus else np.zeros(0)
    lage = np.array([r["lage_mm"] for r in aus if "lage_mm" in r]) if aus else np.zeros(0)
    flip = int(sum(1 for r in aus if r["frisch"] and r.get("dreh", 0) > 90))   # gehaltene Ausgabe (steht max. 0,7 s still) zaehlt nicht
    vert = int(sum(r.get("vertauscht", False) for r in aus))
    zeilen.append(f"{name}: sichtbar {len(sicht)} Bilder, Hand ausgegeben {abd:.0f} %, Drehfehler Median {np.median(dreh) if len(dreh) else float('nan'):.0f} Grad "
                  f"(P95 {np.percentile(dreh, 95) if len(dreh) else float('nan'):.0f}), Lage Median {np.median(lage) if len(lage) else float('nan'):.0f} mm, "
                  f"umgeklappt (>90 Grad) {flip}, Seite vertauscht {vert}")
    namen = []
    for r in erg:
        if r["info"] not in namen: namen.append(r["info"])
    if name.startswith("orient"):
        for nm in namen:
            if nm == "Uebergang": continue
            rr = [r for r in erg if r["info"] == nm and r["aus"] and "dreh" in r][10:]              # nach dem Einschwingen
            d = np.median([r["dreh"] for r in rr]) if rr else float("nan")
            if quelle == "bild" and len(rr) < 5: zeilen.append(f"   --     {nm}: von MediaPipe nicht erkannt"); continue
            good = bool(rr) and d < 35
            ok &= good; zeilen.append(f"   {'OK ' if good else 'FEHLER'} {nm}: Drehfehler {d:.0f} Grad, ausgegeben {len(rr)}/30")
    if name.startswith("rand"):
        unten = [r for r in erg if not all(r["sichtbar"])]
        geist = sum(1 for r in unten if r["frisch"] and r.get("seitlich_mm", 0) > 60)
        tief = [r["lage_mm"] for r in unten if r["aus"] and "lage_mm" in r]
        zeilen.append(f"   ausserhalb/teilweise sichtbar {len(unten)} Bilder: quer zur Blickrichtung > 6 cm daneben {geist}, "
                      f"Abstand (Tiefe) Median {np.median(tief) if tief else 0:.0f} mm, Drehfehler max {max([r.get('dreh', 0) for r in erg]):.0f} Grad")
        ok &= geist <= 2 and max([r.get("dreh", 0) for r in erg]) < 60
    zeilen[0] += f", ausserhalb der Randzone ausgegeben {abd_kern:.0f} %"
    ok &= flip <= max(2, 0.03 * len(aus)) and vert == 0 and (abd_kern >= 95 or quelle == "bild")
    return zeilen, ok

def main():
    ap = argparse.ArgumentParser(); ap.add_argument("szenen", nargs="*"); ap.add_argument("--video", action="store_true")
    ap.add_argument("--quelle", choices=("punkte", "bild"), default="punkte", help="punkte: wahre Punkte + Rauschen statt MediaPipe; bild: gerenderte Hand durch MediaPipe")
    ap.add_argument("--flip", type=float, default=0.0, help="nur punkte: Wahrscheinlichkeit falscher Labels je Bild/Auge"); a = ap.parse_args()
    alles_ok = True; bericht = []
    for name in (a.szenen or list(SZENEN)):
        t = time.time(); erg = lauf(name, SZENEN[name](), a.video, a.quelle, a.flip); z, ok = bewerte(name, erg, a.quelle); alles_ok &= ok
        z[0] += f"  [{time.time() - t:.0f} s]  {'BESTANDEN' if ok else 'NICHT BESTANDEN'}"; bericht += z
        print("\n".join(z), flush=True)
    open(os.path.join(HIER, "aufnahmen", f"pruefstand_bericht_{a.quelle}.txt"), "w", encoding="utf-8").write("\n".join(bericht) + "\n")
    print("ERGEBNIS:", "BESTANDEN" if alles_ok else "NICHT BESTANDEN"); return 0 if alles_ok else 1

if __name__ == "__main__": sys.exit(main())

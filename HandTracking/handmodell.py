"""Erzeugt eigene SteamVR-Rendermodelle der Hand (OBJ + MTL + PNG): glattes, geschlossenes Netz mit Skinning auf das OpenVR-Skelett.
Ablauf: anatomisches Volumen (Signed Distance Field: Finger-Kapseln mit Gelenkverdickung, flache Mittelhand, Daumenballen, Handgelenk)
-> Oberflaeche per Surface Nets -> Taubin-Glaettung -> Skinning-Gewichte (bis 4 Knochen je Ecke) -> je Handform-Variante
(handposen.VARIANTEN) mit Linear Blend Skinning gebeugt. Eigene Geometrie, keine fremden Assets (Meta-Haende nicht verwendet).
SteamVR-Rendermodelle sind statisch: der Treiber schaltet zur Laufzeit zwischen den gebeugten Varianten um (Feed hflags Bit 16-23).
Ziel: treiber/psvr2hands/resources/rendermodels/psvr2hands_<stil>_<seite>[_p<k>]/   (ohne _p<k> = Variante 0, fuer alte Treiber)
Koordinaten: Handgelenk (Knochen 1) = Ursprung der Geraetepose, Achsen wie der Ruherahmen des Retargeters (Finger -Z).
Netz (Standard ab 2026-12-13): --netz cc0 = realistische, geriggte CC0-Hand (cc0hand.py, Quelle/Lizenz assets/hand_cc0_godotxr);
--netz eigen = eigenes SDF-Netz. Stile: quest3 = weiss, halbtransparent, Umriss (invertierte Huelle); hell/dunkel = Hauttextur (CC0).
Aufruf: python handmodell.py [--vorschau] [--skala 1.0|auto] [--netz cc0|eigen]   (auto: Handgroesse aus dem neuesten Mitschnitt)"""
import os, sys, zlib, struct, pickle, numpy as np
from retarget import Retargeter, fk, CHAINS, LM
import handposen, shutil
import cc0hand

HIER = os.path.dirname(os.path.abspath(__file__))
ZIEL = os.path.join(HIER, "treiber", "psvr2hands", "resources", "rendermodels")
# Stil: (Kern RGBA, Huelle RGBA oder None, Huellen-Zugabe m). Quest-3-Stil: hell, kuehl, halbtransparent, weicher Rand durch Huelle.
STILE = {"quest3": ((214, 224, 238, 170), (236, 243, 255, 60), 0.0018),
         "hell": ((233, 196, 170, 255), None, 0.0), "dunkel": ((128, 88, 66, 255), None, 0.0),
         "unsichtbar": ((0, 0, 0, 0), None, 0.0)}
NETZ = "cc0"            # Quelle der Handgeometrie: "cc0" (realistisch, geriggt) oder "eigen" (SDF)
# CC0-Stile: (Kern RGBA oder Texturdatei, Umriss RGBA oder None, Umrissbreite m). Umriss = invertierte, aufgeweitete Huelle:
# bei Rueckseiten-Culling nur am Rand der Silhouette sichtbar (Quest-Look).
STILE_CC0 = {"quest3": ((206, 213, 226, 150), (248, 250, 255, 235), 0.0016),
             "hell": (cc0hand.TEXTUR["hell"], None, 0.0), "dunkel": (cc0hand.TEXTUR["dunkel"], None, 0.0)}
VOXEL = 0.0028          # m: Rasterweite des Volumens (Netzfeinheit)

# ---------------- Volumen (SDF) ----------------
def _seg(X, a, b):
    """Abstand der Punkte X zur Strecke a-b und Parameter t in [0,1]."""
    ab = b - a; t = np.clip(((X - a) @ ab) / max(float(ab @ ab), 1e-12), 0, 1); return np.linalg.norm(X - (a + t[:, None] * ab), axis=1), t

def smin(a, b, k):
    """Glatte Vereinigung (polynomiell), k = Uebergangsbreite in m."""
    h = np.clip(0.5 + 0.5 * (b - a) / k, 0, 1); return b * (1 - h) + a * h - k * h * (1 - h)

class Volumen:
    """Anatomisches Handvolumen im Ruheraum (Ursprung Handgelenk). Radien in m nach typischen Fingerdicken (Erwachsene)."""
    #            Grundglied   Mittelglied   Endglied/Spitze  (Daumen: Mittelhand, Grund, End)
    RADIEN = [(0.0118, 0.0102, 0.0090, 0.0082), (0.0098, 0.0088, 0.0080, 0.0072), (0.0101, 0.0091, 0.0082, 0.0074),
              (0.0096, 0.0086, 0.0078, 0.0070), (0.0086, 0.0077, 0.0070, 0.0063)]
    def __init__(self, seite):
        rt = Retargeter(seite); self.P = rt.Pr - rt.Pr[1]; P = self.P
        L = handposen.rest_lm(seite) - rt.Pr[1]; self.L = L
        self.n = np.cross(L[5] - L[0], L[17] - L[0]); self.n /= np.linalg.norm(self.n)          # Handflaechen-Normale (Vorzeichen egal)
        self.lang = (L[9] - L[0]) / np.linalg.norm(L[9] - L[0])
        self.finger = []                                                                          # (Punktfolge, Radien)
        for f, (ch, lm) in enumerate(zip(CHAINS, LM)):
            pts = [P[j] for j in (ch if f == 0 else ch[1:])]                                    # Daumen ab Mittelhand, Finger ab Grundgelenk
            self.finger.append((pts, self.RADIEN[f]))
        self.mcp = [L[k] for k in (5, 9, 13, 17)]

    def flach(self, X, a, b, r, dicke):
        """Kapsel a-b, in Richtung der Handflaechennormale auf 'dicke' (Anteil) abgeflacht."""
        d = X - a; ab = b - a; t = np.clip((d @ ab) / float(ab @ ab), 0, 1); v = d - t[:, None] * ab
        vn = v @ self.n; v = v + (vn / dicke - vn)[:, None] * self.n; return np.linalg.norm(v, axis=1) - r

    def __call__(self, X):
        X = np.atleast_2d(X); L = self.L
        # Mittelhand: Faecher Handgelenk -> Grundgelenke, flach (Handflaechendicke ~ 2,6-3 cm)
        basis = L[0] + 0.012 * self.lang
        d = self.flach(X, basis, L[5] - 0.004 * self.lang, 0.016, 0.62)
        for k, m in enumerate(self.mcp[1:]): d = smin(d, self.flach(X, basis, m - 0.004 * self.lang, 0.0165 - 0.0012 * k, 0.62), 0.012)
        for a, b in ((5, 9), (9, 13), (13, 17)): d = smin(d, self.flach(X, L[a], L[b], 0.0115, 0.75), 0.010)   # Knoechelreihe
        d = smin(d, self.flach(X, L[0] - 0.02 * self.lang, L[0] + 0.01 * self.lang, 0.0225, 0.62), 0.014)   # Handgelenk
        d = smin(d, self.flach(X, L[0] + 0.015 * self.lang, 0.5 * (L[1] + L[2]), 0.0155, 0.72), 0.018)      # Daumenballen (weich eingebunden)
        # Finger: Kapseln je Glied, Radius entlang des Glieds interpoliert, leichte Gelenkverdickung
        for pts, rs in self.finger:
            for k in range(len(pts) - 1):
                dist, t = _seg(X, pts[k], pts[k + 1]); r = rs[min(k, 3)] * (1 - t) + rs[min(k + 1, 3)] * t
                r = r * (1 + 0.06 * np.exp(-((t * (1 - t)) / 0.02)))                                         # Gelenke etwas dicker
                d = smin(d, dist - r, 0.004 if k else 0.008)
        return d

# ---------------- Oberflaeche ----------------
def surface_nets(f, x0, h):
    """Naive Surface Nets: f (nx,ny,nz) Abstandswerte (<0 innen) -> (Ecken, Vierecke). Ecke je Zelle mit Vorzeichenwechsel."""
    inn = f < 0; nx, ny, nz = f.shape
    ecken = [(0, 0, 0), (1, 0, 0), (0, 1, 0), (1, 1, 0), (0, 0, 1), (1, 0, 1), (0, 1, 1), (1, 1, 1)]
    kanten = [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)]
    C = [f[i:nx - 1 + i, j:ny - 1 + j, k:nz - 1 + k] for i, j, k in ecken]
    s = sum((c < 0).astype(np.int8) for c in C); aktiv = (s > 0) & (s < 8)
    summe = np.zeros(aktiv.shape + (3,)); anz = np.zeros(aktiv.shape)
    for a, b in kanten:
        fa, fb = C[a], C[b]; m = (fa < 0) != (fb < 0)
        t = np.where(m, fa / np.where(m, fa - fb, 1), 0)
        pa, pb = np.array(ecken[a], float), np.array(ecken[b], float)
        summe += m[..., None] * (pa + t[..., None] * (pb - pa)); anz += m
    idx = -np.ones(aktiv.shape, np.int64); I = np.argwhere(aktiv); idx[aktiv] = np.arange(len(I))
    V = x0 + h * (I + summe[aktiv] / anz[aktiv][:, None])
    Q = []
    for ax in range(3):                                      # Gitterkanten entlang ax mit Vorzeichenwechsel -> Viereck der 4 Nachbarzellen
        sl = [slice(None)] * 3; sl[ax] = slice(0, -1); a = inn[tuple(sl)]; sl[ax] = slice(1, None); b = inn[tuple(sl)]
        wechsel = a != b; o1, o2 = [d for d in range(3) if d != ax]
        for p in np.argwhere(wechsel):
            if p[o1] == 0 or p[o2] == 0 or p[o1] >= f.shape[o1] - 1 or p[o2] >= f.shape[o2] - 1: continue
            zellen = []
            for d1, d2 in ((0, 0), (1, 0), (1, 1), (0, 1)):
                c = p.copy(); c[o1] -= d1; c[o2] -= d2; zellen.append(idx[tuple(c)])
            if min(zellen) < 0: continue
            Q.append(zellen if a[tuple(p)] else zellen[::-1])
    return V, np.array(Q)

def taubin(V, F, n=12, lam=0.5, mu=-0.53):
    nb = [set() for _ in range(len(V))]
    for a, b, c in F: nb[a] |= {b, c}; nb[b] |= {a, c}; nb[c] |= {a, b}
    rows = np.repeat(np.arange(len(V)), [len(s) for s in nb]); cols = np.concatenate([list(s) for s in nb]).astype(np.int64)
    deg = np.array([len(s) for s in nb], float)
    for k in range(2 * n):
        M = np.zeros_like(V); np.add.at(M, rows, V[cols]); M /= np.maximum(deg, 1)[:, None]
        V = V + (lam if k % 2 == 0 else mu) * (M - V)
    return V

def normalen(V, F):
    fn = np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]]); N = np.zeros_like(V)
    for k in range(3): np.add.at(N, F[:, k], fn)
    return N / np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-12)

def ruhe_netz(seite, zugabe=0.0):
    """-> (Ecken, Dreiecke) der Ruhehand (ungebeugt), aussen orientiert."""
    vol = Volumen(seite); P = vol.P; lo = P.min(0) - 0.05; hi = P.max(0) + 0.05
    ax = [np.arange(lo[k], hi[k] + VOXEL, VOXEL) for k in range(3)]
    G = np.stack(np.meshgrid(*ax, indexing="ij"), -1).reshape(-1, 3)
    f = np.concatenate([vol(G[i:i + 200000]) for i in range(0, len(G), 200000)]).reshape(len(ax[0]), len(ax[1]), len(ax[2])) - zugabe
    V, Q = surface_nets(f, lo, VOXEL); F = np.vstack([Q[:, [0, 1, 2]], Q[:, [0, 2, 3]]])
    V = taubin(V, F)
    # Orientierung: Dreiecksnormale muss mit dem Gradienten des Volumens (nach aussen) zeigen
    c = V[F].mean(1); e = 1e-4; g = np.stack([(vol(c + e * np.eye(3)[k]) - vol(c - e * np.eye(3)[k])) for k in range(3)], 1)
    fn = np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]]); umdrehen = (fn * g).sum(1) < 0
    F[umdrehen] = F[umdrehen][:, ::-1]
    return V, F

# ---------------- Skinning ----------------
def knochen_segmente(seite):
    """-> Liste (Knochenindex, a, b) der Segmente im Ruheraum (Ursprung Handgelenk)."""
    rt = Retargeter(seite); P = rt.Pr - rt.Pr[1]; S = []
    for ch in CHAINS:
        for k in range(len(ch) - 1): S.append((ch[k], P[1] if k == 0 and ch[0] != 2 else P[ch[k]], P[ch[k + 1]]))
    S.append((1, P[1] - 0.03 * (P[12] - P[1]) / np.linalg.norm(P[12] - P[1]), P[1] + 0.25 * (P[12] - P[1])))   # Handgelenk
    return S

def gewichte(V, seite, sigma=0.0075):
    """Skinning-Gewichte (n, 31): Gauss ueber dem Abstand zum Knochensegment, hoechstens 4 Knochen je Ecke."""
    S = knochen_segmente(seite); W = np.zeros((len(V), 31))
    for j, a, b in S:
        d, _ = _seg(V, a, b); W[:, j] = np.maximum(W[:, j], np.exp(-(d / sigma) ** 2) + 1e-12 * (j == 1))
    top = np.argsort(-W, axis=1)[:, 4:]; np.put_along_axis(W, top, 0.0, axis=1)
    return W / W.sum(1, keepdims=True)

def pose_matrizen(seite, L):
    """Knochenmatrizen (31, 3x4) fuer die Pose L (21 Punkte, Ruheraum): Ruhe -> gebeugt, wie der Retargeter sie dem Treiber schickt."""
    rt = Retargeter(seite); o = rt.run(L, pose=(rt.Pr[1], np.eye(3)))
    Pp, Rp = fk(rt.par, rt.t, o["bone_quat"]); Pp = Pp - Pp[1] + (rt.Pr[1] - rt.Pr[1]); Pr = rt.Pr - rt.Pr[1]
    return [(Rp[j] @ rt.Rr[j].T, Pp[j] - Rp[j] @ rt.Rr[j].T @ Pr[j]) for j in range(31)]

def skinne(V, W, M):
    out = np.zeros_like(V)
    for j in np.flatnonzero(W.sum(0) > 0): R, t = M[j]; out += W[:, j:j + 1] * (V @ R.T + t)
    return out

# ---------------- Ausgabe ----------------
def png(pfad, pixel):
    """Minimaler PNG-Schreiber (RGBA, 8 Bit), damit keine Zusatzbibliothek noetig ist."""
    h, w = len(pixel), len(pixel[0]); roh = b"".join(b"\x00" + bytes(c for px in zeile for c in px) for zeile in pixel)
    def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    with open(pfad, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(roh, 9)) + chunk(b"IEND", b""))

def schreibe_obj(name, V, N, F, U, kern, huelle):
    d = os.path.join(ZIEL, name); os.makedirs(d, exist_ok=True)
    zeile = [kern] * 8 + [huelle or kern] * 8; png(os.path.join(d, name + ".png"), [zeile] * 4)
    with open(os.path.join(d, name + ".mtl"), "w", encoding="ascii") as f:
        f.write(f"newmtl {name}\nKa 1 1 1\nKd 1 1 1\nKs 0 0 0\nd 1\nillum 1\nmap_Kd {name}.png\n")
    with open(os.path.join(d, name + ".obj"), "w", encoding="ascii") as f:
        f.write(f"# PSVR2-Hand {name}: eigene Geometrie (SDF + Surface Nets + Skinning), Meter\nmtllib {name}.mtl\no {name}\n")
        f.writelines(f"v {x:.5f} {y:.5f} {z:.5f}\n" for x, y, z in V)
        f.write("vt 0.25 0.5\nvt 0.75 0.5\n")                                   # Spalte 0 Kern, 1 Huelle der 16x4-Textur
        f.writelines(f"vn {x:.3f} {y:.3f} {z:.3f}\n" for x, y, z in N)
        T = (np.asarray(U) > 0.5).astype(int) + 1
        f.write(f"usemtl {name}\n"); f.writelines(f"f {a+1}/{T[a]}/{a+1} {b+1}/{T[b]}/{b+1} {c+1}/{T[c]}/{c+1}\n" for a, b, c in F)
    return d, len(V), len(F)

# Index-Konvention (wie driver.cpp IDX_T/IDX_Q): der Treiber meldet jetzt die Controller-Wurzel statt des Handgelenks.
# Das Modell (im Handgelenksrahmen gebaut) wird deshalb mit W in den Wurzelrahmen gelegt: v' = W v.
IDX_T = {"left": (0.0427, 0.0374, -0.1630), "right": (-0.0427, 0.0374, -0.1630)}
IDX_Q = {"left": (0.3819, -0.0754, 0.0841, 0.9173), "right": (0.3819, 0.0754, -0.0841, 0.9173)}
def index_raum(V, N, name):
    seite = "left" if "left" in name else "right" if "right" in name else None
    if seite is None or os.environ.get("INDEXRAUM", "1") == "0": return V, N
    x, y, z, w = np.array(IDX_Q[seite]) / np.linalg.norm(IDX_Q[seite])
    R = np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)], [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)], [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])
    return np.asarray(V) @ R.T + np.array(IDX_T[seite]), np.asarray(N) @ R.T

def schreibe_obj_cc0(name, V, N, F, UVc, textur, kern, umriss):
    """OBJ mit UV je Dreiecksecke. textur: PNG-Datei der Quelle (wird kopiert) oder None (16x4-Farbtextur aus kern/umriss)."""
    d = os.path.join(ZIEL, name); os.makedirs(d, exist_ok=True)
    if textur: shutil.copyfile(os.path.join(cc0hand.QUELLE, textur), os.path.join(d, name + ".png"))
    else: png(os.path.join(d, name + ".png"), [[kern] * 8 + [umriss or kern] * 8] * 4)
    with open(os.path.join(d, name + ".mtl"), "w", encoding="ascii") as f:
        f.write(f"newmtl {name}\nKa 1 1 1\nKd 1 1 1\nKs 0 0 0\nd 1\nillum 1\nmap_Kd {name}.png\n")
    U = UVc.reshape(-1, 2).copy(); U[:, 1] = 1.0 - U[:, 1]                       # glTF: v nach unten, OBJ: v nach oben
    Uu, ui = np.unique(np.round(U, 5), axis=0, return_inverse=True); ui = ui.reshape(-1, 3) + 1
    with open(os.path.join(d, name + ".obj"), "w", encoding="ascii") as f:
        f.write(f"# PSVR2-Hand {name}: Netz " + ("WebXR generic-hand (immersive-web/webxr-input-profiles, MIT, (c) 2019 Amazon)" if cc0hand.ART == "webxr" else "CC0 (Godot XR Tools Hand, DigitalN8m4r3, CC0 1.0)") + f", Loop-unterteilt, LBS, Meter\nmtllib {name}.mtl\no {name}\n")
        V, N = index_raum(V, N, name)
        f.writelines(f"v {x:.5f} {y:.5f} {z:.5f}\n" for x, y, z in V)
        f.writelines(f"vt {u:.5f} {v:.5f}\n" for u, v in Uu)
        f.writelines(f"vn {x:.3f} {y:.3f} {z:.3f}\n" for x, y, z in N)
        f.write(f"usemtl {name}\n")
        f.writelines(f"f {a+1}/{ta}/{a+1} {b+1}/{tb}/{b+1} {c+1}/{tc}/{c+1}\n" for (a, b, c), (ta, tb, tc) in zip(F, ui))
    return d, len(V), len(F)

def ziel_cc0(h, variante, seite):
    """Zielpunkte der Variante im Ruheraum; Pinch-Formen per IK so, dass sich Daumen- und Zeigefingerspitze im Netz beruehren."""
    T = handposen.darstellung(variante, seite) - h.rt.Pr[1]
    if handposen.VARIANTEN[variante][0].startswith("pinch"): return h.pinch_ik(T)
    if variante < len(handposen.STUFEN) and handposen.STUFEN[variante][0] == 1: return h.daumen_an(T)
    return T

def schreibe_modell_cc0(stil, seite, variante=0, skala=1.0):
    name = f"psvr2hands_{stil}_{seite}" + (f"_p{variante}" if variante >= 0 else "")
    kern, umriss, breite = STILE_CC0[stil]; h = cc0hand.hand(seite)
    T = ziel_cc0(h, max(variante, 0), seite)
    V = h.pose(T, skala); N = cc0hand.normalen(V, h.F); F = h.F
    if isinstance(kern, str) and cc0hand.ART != "cc0": kern = {"hell": (233, 196, 170, 255), "dunkel": (128, 88, 66, 255)}[stil]   # Texturen passen nur zum CC0-Netz
    if isinstance(kern, str): return schreibe_obj_cc0(name, V, N, F, h.UVc, kern, None, None)
    UVc = np.full((len(F), 3, 2), [0.25, 0.5])
    if umriss is not None:                                                        # Huelle: aufgeweitet, Windung umgedreht
        V2 = V + N * breite; F = np.vstack([F, F[:, ::-1] + len(V)]); V = np.vstack([V, V2]); N = np.vstack([N, -N])
        UVc = np.vstack([UVc, np.full((len(h.F), 3, 2), [0.75, 0.5])])
    return schreibe_obj_cc0(name, V, N, F, UVc, None, kern, umriss)

_CACHE = {}
def basis(seite, zugabe=0.0):
    k = (seite, zugabe)
    if k not in _CACHE: V, F = ruhe_netz(seite, zugabe); _CACHE[k] = (V, F, gewichte(V, seite))
    return _CACHE[k]

def hand_netz(seite, zugabe=0.0, variante=0, skala=1.0):
    """-> (Ecken, Normalen, Dreiecke) der Hand in Variante 'variante' (Index in handposen.VARIANTEN)."""
    if NETZ == "cc0":
        h = cc0hand.hand(seite); V = h.pose(ziel_cc0(h, variante, seite), skala)
        if zugabe: V = V + cc0hand.normalen(V, h.F) * zugabe
        return V, cc0hand.normalen(V, h.F), h.F
    V, F, W = basis(seite, zugabe); L = handposen.darstellung(variante, seite)
    Vp = skinne(V, W, pose_matrizen(seite, L)) * skala
    return Vp, normalen(Vp, F), F

def schreibe_modell(stil, seite, variante=0, skala=1.0):
    if NETZ == "cc0" and stil in STILE_CC0: return schreibe_modell_cc0(stil, seite, variante, skala)
    kern, huelle, zug = STILE[stil]; name = f"psvr2hands_{stil}_{seite}" + (f"_p{variante}" if variante >= 0 else "")
    if stil == "unsichtbar":   # SteamVR braucht ein gueltiges Netz: ein winziges, voll transparentes Dreieck
        V = np.array([[0, 0, 0], [0.0005, 0, 0], [0, 0.0005, 0]]); N = np.array([[0, 0, 1.0]] * 3); F = np.array([[0, 1, 2]]); U = np.zeros(3)
    else:
        V, N, F = hand_netz(seite, 0.0, max(variante, 0), skala); U = np.full(len(V), 0.25)
        if huelle is not None:
            V2, N2, F2 = hand_netz(seite, zug, max(variante, 0), skala); F = np.vstack([F, F2 + len(V)]); V = np.vstack([V, V2]); N = np.vstack([N, N2]); U = np.r_[U, np.full(len(V2), 0.75)]
    return schreibe_obj(name, V, N, F, U, kern, huelle)

def pruefe(d, nv, nf):
    """Selbstpruefung: Netz endlich, Indizes gueltig, Groesse plausibel, geschlossen (jede Kante genau zweimal)."""
    name = os.path.basename(d); V, F = [], []
    for z in open(os.path.join(d, name + ".obj"), encoding="ascii"):
        if z.startswith("v "): V.append([float(x) for x in z.split()[1:]])
        elif z.startswith("f "): F.append([int(p.split("/")[0]) - 1 for p in z.split()[1:]])
    V, F = np.array(V), np.array(F)
    assert len(V) == nv and len(F) == nf and np.isfinite(V).all() and F.min() >= 0 and F.max() < len(V)
    ext = V.max(0) - V.min(0)
    if "unsichtbar" not in name:
        assert 0.10 < ext.max() < 0.30, ext
        E = np.sort(np.vstack([F[:, [0, 1]], F[:, [1, 2]], F[:, [2, 0]]]), 1); _, c = np.unique(E, axis=0, return_counts=True)
        if NETZ == "cc0":                                                   # CC0: Kern geschlossen; Huelle (Umriss) ist eigene geschlossene Schale
            assert (c == 2).all(), f"Netz nicht geschlossen: {np.bincount(c)}"
            return ext
        assert (c >= 2).all() and (c > 2).sum() <= 1e-3 * len(c), f"Netz nicht geschlossen: {np.bincount(c)}"   # Surface Nets: selten nicht-mannigfaltige Kanten
    return ext

def neuester_mitschnitt():
    import glob
    k = sorted(glob.glob(os.path.join(HIER, "aufnahmen", "mitschnitt_*.pkl")) + glob.glob(os.path.join(HIER, "aufnahmen", "mitschnitt.pkl")), key=os.path.getmtime)
    return k[-1] if k else None

def skala_aus_mitschnitt(pfad=None):
    """Handgroesse des Nutzers: Median Handgelenk->Mittelfinger-Grundgelenk aus Stereo-Messungen / Referenzhand."""
    import geom
    from tracker import stereo
    if geom.T is None: geom.T = [np.array(t) for t in np.load(os.path.join(HIER, "aufnahmen", "roh1", "kamera_T.npy"))]
    pfad = pfad or neuester_mitschnitt()
    if pfad is None: return 1.0, 0
    M = pickle.load(open(pfad, "rb")); Lm = []
    for m in M[::4]:
        for la, pa in m[1][0]:
            for lb, pb in m[1][1]:
                if la == lb and (r := stereo(pa, pb)) is not None: Lm.append(np.linalg.norm(r[0][9] - r[0][0]))
    ref = np.linalg.norm(handposen.rest_lm("right")[9] - handposen.rest_lm("right")[0])
    return float(np.clip(np.median(Lm) / ref, 0.85, 1.25)) if len(Lm) > 20 else 1.0, len(Lm)

def vorschau(seite="right", ziel=None):
    """Schattierte Vorschau aller Varianten (Draufsicht Handruecken) als PNG."""
    import cv2
    rt = Retargeter(seite); L0 = handposen.rest_lm(seite) - rt.Pr[1]
    n = np.cross(L0[5] - L0[0], L0[17] - L0[0]); n /= np.linalg.norm(n); a = (L0[9] - L0[0]) / np.linalg.norm(L0[9] - L0[0])
    b = np.cross(n, a); zeilen = []
    for blick, (ex, ey, ez) in (("Handflaechen-Normale", (b, -a, n)), ("seitlich", (n, -a, -b))):
        A = np.stack([ex, ey, ez]); bilder = []
        for k, (name, fn) in enumerate(handposen.VARIANTEN):
            if name not in getattr(handposen, "VORSCHAU", [name]): continue
            V, N, F = hand_netz(seite, 0.0, k); img = np.full((330, 240, 3), 34, np.uint8)
            X = V @ A.T; Nn = N @ A.T; lo = np.array([-0.12, -0.20]); s = 1000.0
            licht = np.array([0.3, -0.4, 0.85]); licht /= np.linalg.norm(licht)
            for f in F[np.argsort(X[F][:, :, 2].mean(1))]:
                pts = np.stack([(X[f, 0] - lo[0]) * s, (X[f, 1] - lo[1]) * s], 1).astype(np.int32)
                hell = int(np.clip(50 + 200 * max(0.0, float(Nn[f].mean(0) @ licht)), 0, 255)); cv2.fillConvexPoly(img, pts, (hell, hell, int(hell * 0.97)))
            Lp = (fn(seite) - rt.Pr[1]) @ A.T                                          # Soll-Gelenkpunkte der Pose (rot)
            for p in Lp: cv2.circle(img, (int((p[0] - lo[0]) * s), int((p[1] - lo[1]) * s)), 2, (0, 0, 255), -1)
            cv2.putText(img, name, (6, 322), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (200, 200, 200), 1); bilder.append(img)
        zeilen.append(np.hstack(bilder))
    out = ziel or os.path.join(HIER, "aufnahmen", f"handmodell_{seite}.png"); cv2.imwrite(out, np.vstack(zeilen)); return out

if __name__ == "__main__":
    skala = 1.0
    if "--netz" in sys.argv: NETZ = sys.argv[sys.argv.index("--netz") + 1]; assert NETZ in ("cc0", "eigen"), "--netz cc0|eigen"
    if "--skala" in sys.argv:
        w = sys.argv[sys.argv.index("--skala") + 1]
        if w == "auto": skala, n = skala_aus_mitschnitt(); print(f"Handgroesse aus Mitschnitt ({n} Messungen): Skala {skala:.3f}")
        else: skala = float(w); assert 0.7 <= skala <= 1.4, "Skala 0,7..1,4"
    for stil in STILE:
        for seite in ("left", "right"):
            for k in [-1] + list(range(len(handposen.VARIANTEN))):    # -1 = Name ohne Varianten-Endung (= Variante 0)
                d, nv, nf = schreibe_modell(stil, seite, k, skala)
                ext = pruefe(d, nv, nf)
                if k <= 0 or stil == "quest3": print(f"{os.path.basename(d):34s} Ecken {nv:6d} Dreiecke {nf:6d} Ausdehnung cm {np.round(ext * 100, 1)}")
    if "--vorschau" in sys.argv: print(vorschau("right"), vorschau("left"))

"""Realistisches, geriggtes Handmodell (CC0) fuer die SteamVR-Rendermodelle.
Quelle: Godot XR Tools, Ordner addons/godot-xr-tools/hands (hand_l.gltf, hand_r.gltf, *_realistic_baseColor.png),
Autor DigitalN8m4r3 (Miodrag Sejic), Lizenz CC0 1.0 (assets/hand_cc0_godotxr/License.md, About.md, commit.txt = Stand).
Ablauf: glTF laden (Netz, UV, 26 OpenXR-Gelenke, Skin-Gewichte) -> Ecken verschweissen -> 1x Loop-Unterteilung (glatter,
Gewichte mit unterteilt) -> Aehnlichkeitstransformation (Kabsch + Massstab) der Gelenkkoepfe auf die Referenzhand im Ruheraum
(Ursprung Handgelenk, wie handmodell.py) -> je Handform: Gelenkrotationen aus den 21 Zielpunkten, Knochenlaengen des Modells,
Linear Blend Skinning mit den Original-Gewichten."""
import os, json, base64, struct, numpy as np
import handposen
from retarget import Retargeter

HIER = os.path.dirname(os.path.abspath(__file__))
QUELLE = os.path.join(HIER, "assets", "hand_cc0_godotxr")
# Netzquelle (Live-Test 2026-12-13: "Hand unfoermig, wechsel das Modell"): "webxr" = WebXR-Standardhand (immersive-web/webxr-input-profiles,
# generic-hand, MIT, assets/hand_webxr/QUELLE.md) - Standard; "cc0" = Godot-XR-Tools-Hand. Umschalten: Umgebungsvariable HANDNETZ.
ART = os.environ.get("HANDNETZ", "webxr")
QUELLE_WEBXR = os.path.join(HIER, "assets", "hand_webxr")
def _webxr_name(n):
    """WebXR-Gelenkname -> Name wie im CC0-Netz (ohne Seitenendung)."""
    if n == "wrist": return "Wrist"
    teile = n.replace("-finger", "").split("-")
    f = {"thumb": "Thumb", "index": "Index", "middle": "Middle", "ring": "Ring", "pinky": "Little"}[teile[0]]
    g = {"metacarpal": "Metacarpal", "proximal": "Proximal", "intermediate": "Intermediate", "distal": "Distal", "tip": "Tip"}[teile[-1]]
    return f"{f}_{g}"
CT = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
NC = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}
FINGER = ["Thumb", "Index", "Middle", "Ring", "Little"]
GLIED = {0: ["Metacarpal", "Proximal", "Distal", "Tip"], 1: ["Proximal", "Intermediate", "Distal", "Tip"]}
LMK = [[1, 2, 3, 4], [5, 6, 7, 8], [9, 10, 11, 12], [13, 14, 15, 16], [17, 18, 19, 20]]   # MediaPipe-Punkt je Gelenkkopf
TEXTUR = {"hell": "caucasian_realistic_baseColor.png", "dunkel": "african_realistic_baseColor.png"}

def lade_gltf(seite):
    """-> V, UV, J (n,4), W (n,4), F (m,3), Gelenknamen, Bind-Matrizen (Gelenk -> Netzraum, 4x4)."""
    if ART == "webxr":
        raw = open(os.path.join(QUELLE_WEBXR, "left.glb" if seite == "left" else "right.glb"), "rb").read()
        assert raw[:4] == b"glTF" and struct.unpack("<I", raw[4:8])[0] == 2, "kein glTF-2-Binaerformat"
        n0 = struct.unpack("<I", raw[12:16])[0]; g = json.loads(raw[20:20 + n0])
        n1 = struct.unpack("<I", raw[20 + n0:24 + n0])[0]; bufs = [raw[28 + n0:28 + n0 + n1]]
    else:
        f = os.path.join(QUELLE, "hand_l.gltf" if seite == "left" else "hand_r.gltf")
        g = json.load(open(f, encoding="utf-8"))
        bufs = []
        for b in g["buffers"]:
            uri = b["uri"]
            if not uri.startswith("data:"): raise ValueError("nur eingebettete Puffer erwartet")
            bufs.append(base64.b64decode(uri.split(",", 1)[1]))
    def acc(i):
        a = g["accessors"][i]; bv = g["bufferViews"][a["bufferView"]]; n = NC[a["type"]]; dt = np.dtype(CT[a["componentType"]])
        off = bv.get("byteOffset", 0) + a.get("byteOffset", 0); st = bv.get("byteStride", 0) or n * dt.itemsize
        raw = np.frombuffer(bufs[bv["buffer"]], np.uint8, count=st * (a["count"] - 1) + n * dt.itemsize, offset=off)
        idx = np.arange(a["count"])[:, None] * st + np.arange(n * dt.itemsize)[None]
        out = raw[idx].copy().view(dt).reshape(a["count"], n).astype(np.float64 if dt.kind == "f" else np.int64)
        if a.get("normalized") and dt.kind != "f": out = out / np.iinfo(dt).max
        return out
    pr = g["meshes"][0]["primitives"][0]; at = pr["attributes"]
    V = acc(at["POSITION"]); UV = acc(at["TEXCOORD_0"]); J = acc(at["JOINTS_0"]).astype(int); W = acc(at["WEIGHTS_0"])
    F = acc(pr["indices"]).reshape(-1, 3).astype(int)
    sk = g["skins"][0]; namen = [g["nodes"][j]["name"] for j in sk["joints"]]
    if ART == "webxr": namen = [_webxr_name(n) + ("_L" if seite == "left" else "_R") for n in namen]
    IBM = acc(sk["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1)   # glTF: spaltenweise
    B = np.linalg.inv(IBM)
    assert len(V) > 500 and np.isfinite(V).all() and F.max() < len(V) and J.max() < len(namen)
    return V, UV, J, W / np.maximum(W.sum(1, keepdims=True), 1e-12), F, namen, B

def verschweisse(V, F, tol=1e-6):
    """Gleiche Positionen (UV-Naehte) zu einer Ecke -> (Index alt->neu, Positionen neu, Dreiecke neu)."""
    k = np.round(V / tol).astype(np.int64); _, erst, inv = np.unique(k, axis=0, return_index=True, return_inverse=True)
    inv = inv.ravel(); return inv, V[erst], inv[F]

def loop(V, F, A):
    """Eine Loop-Unterteilung (mit Randregeln). A: weitere Ecken-Attribute (n,k), linear mitgefuehrt (Gewichte).
    -> V2, F2, A2, Kantenpunkt-Tabelle (Kante -> neuer Index) fuer die UV-Unterteilung."""
    n = len(V); E = np.sort(np.vstack([F[:, [0, 1]], F[:, [1, 2]], F[:, [2, 0]]]), 1)
    Eu, inv, cnt = np.unique(E, axis=0, return_inverse=True, return_counts=True); inv = inv.ravel()
    gegen = np.concatenate([F[:, 2], F[:, 0], F[:, 1]])                      # gegenueberliegende Ecke je Halbkante
    m = len(Eu); X = np.hstack([V, A]); s = np.zeros((m, X.shape[1])); np.add.at(s, inv, X[gegen])
    rand = cnt == 1
    EP = np.where(rand[:, None], 0.5 * (X[Eu[:, 0]] + X[Eu[:, 1]]), 0.375 * (X[Eu[:, 0]] + X[Eu[:, 1]]) + 0.125 * s)
    # alte Ecken
    nb = np.zeros((n, X.shape[1])); val = np.zeros(n); np.add.at(nb, Eu[:, 0], X[Eu[:, 1]]); np.add.at(nb, Eu[:, 1], X[Eu[:, 0]])
    np.add.at(val, Eu.ravel(), 1)
    beta = np.where(val > 3, 3.0 / (8.0 * np.maximum(val, 1)), 3.0 / 16.0)
    VP = (1 - val * beta)[:, None] * X + beta[:, None] * nb
    rnb = np.zeros((n, X.shape[1])); rv = np.zeros(n); Er = Eu[rand]
    np.add.at(rnb, Er[:, 0], X[Er[:, 1]]); np.add.at(rnb, Er[:, 1], X[Er[:, 0]]); np.add.at(rv, Er.ravel(), 1)
    istr = rv == 2; VP[istr] = 0.75 * X[istr] + 0.125 * rnb[istr]
    X2 = np.vstack([VP, EP]); e = inv.reshape(3, -1).T + n                    # Kantenpunkte je Dreieck (01, 12, 20)
    a, b, c = F[:, 0], F[:, 1], F[:, 2]; ab, bc, ca = e[:, 0], e[:, 1], e[:, 2]
    F2 = np.vstack([np.stack([a, ab, ca], 1), np.stack([ab, b, bc], 1), np.stack([ca, bc, c], 1), np.stack([ab, bc, ca], 1)])
    return X2[:, :3], F2, X2[:, 3:]

def uv_teilen(UVc):
    """UV je Dreiecksecke (m,3,2) linear wie loop() teilen -> (4m,3,2)."""
    a, b, c = UVc[:, 0], UVc[:, 1], UVc[:, 2]; ab, bc, ca = (a + b) / 2, (b + c) / 2, (c + a) / 2
    return np.vstack([np.stack([a, ab, ca], 1), np.stack([ab, b, bc], 1), np.stack([ca, bc, c], 1), np.stack([ab, bc, ca], 1)])

def kabsch_skala(P, Q):
    """s, R, t mit Q ~ s R P + t (ohne Spiegelung)."""
    mp, mq = P.mean(0), Q.mean(0); A, Bq = P - mp, Q - mq; U, S, Vt = np.linalg.svd(A.T @ Bq)
    d = np.sign(np.linalg.det(Vt.T @ U.T)); D = np.diag([1, 1, d]); R = Vt.T @ D @ U.T
    s = (S * np.diag(D)).sum() / (A ** 2).sum(); return s, R, mq - s * R @ mp

def rmin(a, b):
    """Kleinste Rotation, die Richtung a auf b dreht."""
    a = a / np.linalg.norm(a); b = b / np.linalg.norm(b); v = np.cross(a, b); c = float(a @ b)
    if c < -0.999999:
        ax = np.cross(a, [1, 0, 0]); ax = ax if np.linalg.norm(ax) > 1e-6 else np.cross(a, [0, 1, 0]); ax /= np.linalg.norm(ax)
        return 2 * np.outer(ax, ax) - np.eye(3)
    K = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]]); return np.eye(3) + K + K @ K / (1 + c)

class CC0Hand:
    """Ruhehand im Ruheraum (Ursprung Handgelenk der Referenzhand) mit Gewichten; pose(L) -> Ecken der gebeugten Hand."""
    def __init__(self, seite, unterteilen=1):
        self.seite = seite; sfx = "_L" if seite == "left" else "_R"
        V, UV, J, Wg, F, namen, B = lade_gltf(seite)
        Wd = np.zeros((len(V), len(namen))); np.add.at(Wd, (np.repeat(np.arange(len(V)), 4), J.ravel()), Wg.ravel())
        inv, Vw, Fw = verschweisse(V, F)
        Ww = np.zeros((len(Vw), len(namen))); np.add.at(Ww, inv, Wd); Ww /= np.maximum(Ww.sum(1, keepdims=True), 1e-12)
        UVc = UV[F]                                                               # UV je Dreiecksecke (Naehte bleiben erhalten)
        for _ in range(unterteilen):
            Vw, Fw, Ww = loop(Vw, Fw, Ww); UVc = uv_teilen(UVc)
        self.idx = {nm: i for i, nm in enumerate(namen)}; self.sfx = sfx
        kopf = B[:, :3, 3]                                                        # Gelenkkoepfe im Netzraum
        M = np.zeros((21, 3)); M[0] = kopf[self.idx["Wrist" + sfx]]
        for f, nm in enumerate(FINGER):
            for k, gl in enumerate(GLIED[min(f, 1)]): M[LMK[f][k]] = kopf[self.idx[f"{nm}_{gl}{sfx}"]]
        self.rt = Retargeter(seite); T0 = handposen.rest_lm(seite) - self.rt.Pr[1]
        palm = [0, 1, 5, 9, 13, 17]
        s, R, t = kabsch_skala(M[palm], T0[palm])
        self.rest_fehler = float(np.sqrt(((s * M[palm] @ R.T + t - T0[palm]) ** 2).sum(1).mean()))
        assert self.rest_fehler < 0.012, f"Modell passt nicht zur Referenzhand ({self.rest_fehler * 1000:.1f} mm, Seite verwechselt?)"
        self.V = s * Vw @ R.T + t; self.F = Fw; self.W = Ww; self.UVc = UVc
        self.kopf = s * kopf @ R.T + t; self.M = s * M @ R.T + t; self.skala_modell = s; self.T0 = T0
        # Netzorientierung: Dreiecksnormalen nach aussen (vom Schwerpunkt der Gelenke weg, gemittelt)
        fn = np.cross(self.V[self.F[:, 1]] - self.V[self.F[:, 0]], self.V[self.F[:, 2]] - self.V[self.F[:, 0]])
        if ((self.V[self.F].mean(1) - self.V.mean(0)) * fn).sum() < 0: self.F = self.F[:, ::-1]; self.UVc = self.UVc[:, ::-1]

    def matrizen(self, T):
        """Je Gelenk (R, t) mit v' = R v + t fuer die 21 Zielpunkte T (Ruheraum).
        Live-Test 2026-12-13 ("keine anatomisch korrekte Hand", kleiner Finger verbogen): vorher wurden die Netzgelenke auf die Punkte der
        Referenzhand gezogen - deren Proportionen/Kruemmung passen nicht zum Netz, Finger wurden gedehnt und verbogen. Jetzt wird nur die
        Drehung je Glied (Referenz-Ruhe -> Ziel) uebernommen und mit den eigenen Gliedlaengen des Netzes weitergerechnet: Ruhe = Netz wie modelliert."""
        sfx = self.sfx; n = len(self.idx); out = [None] * n; M = self.M; T0 = self.T0
        P = [0, 5, 9, 13, 17]; _, Rp, _ = kabsch_skala(T0[P] - T0[0], T[P] - T[0])
        def setze(nm, R, h_r, h_t):
            if nm + sfx in self.idx: out[self.idx[nm + sfx]] = (R, h_t - R @ h_r)   # WebXR hat kein "Palm"
        for nm in ("Wrist", "Palm"): setze(nm, Rp, M[0], T[0])
        for f, fn in enumerate(FINGER):
            gl = GLIED[min(f, 1)]; lm = LMK[f]
            if f > 0: setze(f"{fn}_Metacarpal", Rp, M[0], T[0])
            Rv = Rp; h_t = Rp @ (M[lm[0]] - M[0]) + T[0]
            for k in range(3):
                d_r = T0[lm[k + 1]] - T0[lm[k]]; d_t = T[lm[k + 1]] - T[lm[k]]
                R = rmin(Rv @ d_r, d_t) @ Rv
                setze(f"{fn}_{gl[k]}", R, M[lm[k]], h_t)
                h_t = h_t + R @ (M[lm[k + 1]] - M[lm[k]]); Rv = R
            setze(f"{fn}_{gl[3]}", Rv, M[lm[3]], h_t)
        frei = [self.W[:, i].sum() for i, o in enumerate(out) if o is None]
        assert all(w < 1e-9 for w in frei), "Gelenk mit Gewichten ohne Pose"
        return [o if o is not None else (np.eye(3), np.zeros(3)) for o in out]

    def kette(self, T, f):
        """Gelenkkoepfe des Netzes (4 Punkte: Basis .. Spitze) von Finger f in der Pose T - wie matrizen()."""
        M, T0 = self.M, self.T0; P = [0, 5, 9, 13, 17]; _, Rp, _ = kabsch_skala(T0[P] - T0[0], T[P] - T[0]); lm = LMK[f]
        Rv = Rp; h = Rp @ (M[lm[0]] - M[0]) + T[0]; out = [h]
        for k in range(3):
            R = rmin(Rv @ (T0[lm[k + 1]] - T0[lm[k]]), T[lm[k + 1]] - T[lm[k]]) @ Rv; h = h + R @ (M[lm[k + 1]] - M[lm[k]]); Rv = R; out.append(h)
        return np.array(out)
    def pinch_ik(self, T, abstand=0.004, schritte=60):
        """Live-Test 3: "Pinch geht nicht" - das Netz hat eigene Gliedlaengen, die Spitzen der Zielpose treffen sich darin nicht.
        CCD-IK abwechselnd an Daumen und Zeigefinger (Zielpunkte um ihre Gelenke drehen), bis sich die Spitzen im Netz bis auf
        'abstand' naehern; Treffpunkt in der Mitte. Schritt je Gelenk hoechstens 0,2 rad (keine Spruenge)."""
        T = np.array(T, float).copy(); ccd = self._ccd(T)
        for _ in range(schritte):
            d_ = self.kette(T, 0)[3]; z_ = self.kette(T, 1)[3]; nd = float(np.linalg.norm(z_ - d_))
            if nd < abstand + 0.001: break
            mitte = (d_ + z_) / 2; e = (z_ - d_) / nd * abstand / 2
            ccd(0, mitte - e); ccd(1, mitte + e)
        return T
    def _ccd(self, T):
        def ccd(f, ziel):
            lm = LMK[f]
            for k in (2, 1, 0):
                ch = self.kette(T, f); a = ch[3] - ch[k]; b = ziel - ch[k]
                R = rmin(a, b); w = np.arccos(np.clip((np.trace(R) - 1) / 2, -1, 1))
                if w > 0.2: R = rmin(a, a + (b / np.linalg.norm(b) * np.linalg.norm(a) - a) * (0.2 / w))
                for j in range(k + 1, 4): T[lm[j]] = T[lm[k]] + R @ (T[lm[j]] - T[lm[k]])
        return ccd
    def daumen_an(self, T, schritte=40):
        """Live-Test 3: "Faust: Daumen steht ab". Daumen angelegt = Daumenspitze des Netzes liegt vorn auf dem Mittelglied des
        ersten eingerollten Fingers (Zeige-, sonst Mittelfinger), sonst quer ueber der Handflaeche am Ringfinger-Grundgelenk."""
        T = np.array(T, float).copy(); ccd = self._ccd(T)
        n = np.cross(T[5] - T[0], T[17] - T[0]); n /= np.linalg.norm(n)
        vorn = n * np.sign(float(((self.kette(T, 2)[3] - self.kette(T, 2)[0]) @ n)) or 1.0)   # Seite, zu der sich die Finger einrollen
        def beugung_f(f):
            ch = self.kette(T, f); a, b = ch[1] - ch[0], ch[3] - ch[1]
            return np.degrees(np.arccos(np.clip(a @ b / np.linalg.norm(a) / np.linalg.norm(b), -1, 1)))
        f = next((f for f in (1, 2) if beugung_f(f) > 60), None)
        if f is not None: ch = self.kette(T, f); ziel = (ch[1] + ch[2]) / 2 + vorn * 0.014
        else: ziel = self.kette(T, 3)[0] + vorn * 0.025
        for _ in range(schritte):
            if np.linalg.norm(self.kette(T, 0)[3] - ziel) < 0.003: break
            ccd(0, ziel)
        return T
    def pose(self, T, skala=1.0):
        Ms = self.matrizen(T); X = np.zeros_like(self.V)
        for j in np.flatnonzero(self.W.sum(0) > 0): R, t = Ms[j]; X += self.W[:, j:j + 1] * (self.V @ R.T + t)
        return X * skala

def normalen(V, F):
    fn = np.cross(V[F[:, 1]] - V[F[:, 0]], V[F[:, 2]] - V[F[:, 0]]); N = np.zeros_like(V)
    for k in range(3): np.add.at(N, F[:, k], fn)
    return N / np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-12)

_C = {}
def hand(seite):
    if seite not in _C: _C[seite] = CC0Hand(seite)
    return _C[seite]

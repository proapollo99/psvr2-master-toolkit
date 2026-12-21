"""Handerkennung mit ONNX-Modellen auf Prozessor (Standard) oder Grafikkarte (DirectML), gleiche Schnittstelle wie dienst.Auge: run(Graubild, ts) -> [(Label, 21x2 Pixel)].
Ablauf wie MediaPipe HandLandmarker im Video-Modus: Handsuche (192x192) nur, solange weniger als 2 Haende verfolgt werden,
danach Handpunkte (224x224) im gedrehten Ausschnitt; der naechste Ausschnitt kommt aus den Punkten dieses Bilds.
Modelle: OpenCV Zoo (aus MediaPipe umgewandelt, Apache 2.0). Laufzeit: gpu_lib (onnxruntime-directml, neben dem CPU-onnxruntime der .venv).
Messung 2026-12-20, 26 echte Bildpaare auf dem Prozessor (i7-14700KF, 1 Faden je Auge): 8,5 ms je Bildpaar, 1,9 Kerne, 32 Stereopaare;
MediaPipe: 16,2 ms, 3,2 Kerne, 12 Stereopaare. Grafikkarte nur mit Vorsicht: 2026-12-20 Bluescreen in nvlddmkm.sys neben SteamVR.
Einrichten (nur Grafikkarte): pip install --no-deps --target gpu_lib onnxruntime-directml==1.24.4; beide .onnx aus opencv_zoo (palm_detection_mediapipe,
handpose_estimation_mediapipe, Stand 2023feb) nach modelle/. Fehlt etwas, nimmt der Dienst die CPU."""
import contextlib, ctypes, os, sys, threading, cv2, numpy as np
HIER = os.path.dirname(os.path.abspath(__file__))
PALM, HAND = (os.path.join(HIER, "modelle", n + "_mediapipe_2023feb.onnx") for n in ("palm_detection", "handpose_estimation"))
_NACH = os.path.join(HIER, "modelle", "handpose_estimation_psvr2.onnx")   # nachtrainiert (nachtraining.py, lokal); fehlt es, bleibt das Original
if os.path.exists(_NACH): HAND = _NACH
# PRAESENZ 0,7: Headset-Test 2026-12-20, 444 echte Haende mit Stereopaar: P1 0,85, 99,8 % bleiben; erfundene Haende im Hintergrund meist < 0,4
SUCHE, PRAESENZ, GLEICH = 0.3, 0.7, 0.3          # Handsuche, Vertrauen in die Handpunkte; GLEICH = Ueberdeckung, ab der zwei Ausschnitte dieselbe Hand sind
TEIL = [0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18]  # Punkte, aus denen MediaPipe den naechsten Ausschnitt bildet

CPU_FAEDEN = 4                                 # je Modelllauf; beide Augen gleichzeitig = 8 Kerne. 2026-12-21: Landmarken 3,1 -> 1,3 ms, Suche 7,5 -> 4,1 ms (1 -> 4 Faeden, ohne Warteschleife)
_GPU = threading.Lock()                        # DirectML vertraegt keine gleichzeitigen Laeufe aus zwei Threads (Test 2026-12-19: Abbruch)

def _ort(anbieter):
    if not anbieter.startswith("Dml"): import onnxruntime; onnxruntime.set_default_logger_severity(3); return onnxruntime
    pfad = os.path.join(HIER, "gpu_lib")
    if "onnxruntime" not in sys.modules: sys.path.insert(0, pfad)
    import onnxruntime
    if pfad in sys.path: sys.path.remove(pfad)
    if "DmlExecutionProvider" not in onnxruntime.get_available_providers(): raise RuntimeError("DirectML nicht verfuegbar")
    onnxruntime.set_default_logger_severity(3); return onnxruntime

def gpu_vorrang_niedrig():
    """Spiel zuerst: GPU-Prioritaet dieses Prozesses auf 'idle' (gemessen 2026-12-19: Spielersatz 114 -> 112 Bilder/s)."""
    g, k = ctypes.WinDLL("gdi32"), ctypes.WinDLL("kernel32"); k.GetCurrentProcess.restype = ctypes.c_void_p
    g.D3DKMTSetProcessSchedulingPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_int]
    return g.D3DKMTSetProcessSchedulingPriorityClass(k.GetCurrentProcess(), 0) == 0

def _anker():
    return np.concatenate([np.repeat(np.stack(np.meshgrid((np.arange(n) + 0.5) / n, (np.arange(n) + 0.5) / n), -1).reshape(-1, 2), m, 0) for n, m in ((24, 2), (12, 6))]).astype(np.float32)

def _quader(cx, cy, w, h, a, k, dy):
    """Ausschnitt um k vergroessern (Quadrat ueber die lange Seite), entlang der Handachse um dy verschieben -> (cx, cy, Seite, Winkel)."""
    s, c = np.sin(a), np.cos(a); return np.array([cx - h * dy * s, cy + h * dy * c, max(w, h) * k, a])

def _iou(a, b):
    x = np.minimum(a[0] + a[2] / 2, b[0] + b[2] / 2) - np.maximum(a[0] - a[2] / 2, b[0] - b[2] / 2); y = min(a[1] + a[2] / 2, b[1] + b[2] / 2) - max(a[1] - a[2] / 2, b[1] - b[2] / 2)
    i = max(x, 0) * max(y, 0); return i / (a[2] ** 2 + b[2] ** 2 - i)

def _winkel(p, q): w = np.pi / 2 - np.arctan2(-(q[1] - p[1]), q[0] - p[0]); return w - 2 * np.pi * np.floor((w + np.pi) / (2 * np.pi))

class Kontrast:
    """Oertlicher Kontrast nach Licht: dunkles Bild -> stark, helles -> schwach (dort hebt stark nur Rauschen an).
    26 echte Bilder 2026-12-19 (Zimmer mit Deckenlampe, Haende dunkel): Stereopaare ohne 9, Staerke 1,5: 16, 3: 24, 10 mit 4x4 Feldern: 32.
    Gemessen wird der Median: die Lampe im Bild macht die hellsten Stellen als Lichtmass unbrauchbar."""
    def __init__(self): self.c = cv2.createCLAHE(clipLimit=10.0, tileGridSize=(4, 4)); self.k = None
    def apply(self, g):
        k = float(np.interp(np.median(g[::8, ::8]), [60, 100], [10.0, 1.5])); self.k = k if self.k is None else 0.9 * self.k + 0.1 * k   # weich, sonst flackert das Bild
        self.c.setClipLimit(self.k); return self.c.apply(g)

_SITZ = {}                                        # beide Augen teilen sich die Modelle (halber Grafikspeicher)
def _sitzungen(anbieter):
    if anbieter not in _SITZ:
        ort = _ort(anbieter); o = ort.SessionOptions(); o.intra_op_num_threads = 2 if anbieter.startswith("Dml") else CPU_FAEDEN; o.add_session_config_entry("session.intra_op.allow_spinning", "0")
        if anbieter.startswith("Dml"): o.enable_mem_pattern = False; o.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
        _SITZ[anbieter] = tuple(ort.InferenceSession(p, o, providers=[anbieter]) for p in (PALM, HAND))
    return _SITZ[anbieter]

def schliesse():
    """Vor Prozessende aufrufen: DirectML-Modelle geordnet freigeben (sonst gelegentlich Absturz beim Beenden)."""
    import gc
    with _GPU: _SITZ.clear(); gc.collect()

class AugeGPU:
    def __init__(self, E, h, anbieter="DmlExecutionProvider"):
        self.palm, self.hand = _sitzungen(anbieter); self.sperre = _GPU if anbieter.startswith("Dml") else contextlib.nullcontext()   # Prozessor: beide Augen gleichzeitig
        self.clahe = Kontrast(); self.E, self.h = E, h; self.roi = []; self.hinweis = []; self.anker = _anker()
        for _ in range(3): self._suche(np.zeros((h, E), np.uint8)); self._punkte(np.zeros((h, E), np.uint8), np.array([E / 2, h / 2, 200.0, 0.0]))   # Aufwaermen: erste Laeufe uebersetzen Shader

    def _suche(self, g):
        S = max(self.E, self.h); s = 192 / S; b = np.zeros((192, 192), np.float32); k = cv2.resize(g, (round(self.E * s), round(self.h * s)), interpolation=cv2.INTER_AREA)
        ox, oy = (192 - k.shape[1]) // 2, (192 - k.shape[0]) // 2; b[oy:oy + k.shape[0], ox:ox + k.shape[1]] = k / 255.0
        x = cv2.cvtColor(b, cv2.COLOR_GRAY2RGB)[None]        # nicht np.repeat: 0,5 ms mit gesperrtem Interpreter
        with self.sperre: r, p = self.palm.run(None, {"input_1": x})
        p = 1 / (1 + np.exp(-np.clip(p[0, :, 0], -100, 100))); m = np.nonzero(p >= SUCHE)[0]
        if not len(m): return []
        r, p = r[0, m].astype(float) / 192, p[m]; A = self.anker[m]; c = r[:, :2] + A; wh = r[:, 2:4]; kp = r[:, 4:].reshape(-1, 7, 2) + A[:, None]; erg = []; rest = np.argsort(-p)
        while len(rest) and len(erg) < 4:                                  # gewichtete Nicht-Maximum-Unterdrueckung wie MediaPipe
            lo, hi = c[rest] - wh[rest] / 2, c[rest] + wh[rest] / 2; i = np.clip(np.minimum(hi, hi[0]) - np.maximum(lo, lo[0]), 0, None).prod(1)
            g_ = i / (wh[rest].prod(1) + wh[rest[0]].prod() - i) > 0.3; q = rest[g_] if g_.any() else rest[:1]; w = p[q] / p[q].sum()
            f = lambda X: np.tensordot(w, X[q], 1) * S; cc, ww, kk = f(c), f(wh), f(kp); v = np.array([ox, oy]) / s; cc = cc - v; kk = kk - v
            erg.append(_quader(*cc, *ww, _winkel(kk[0], kk[2]), 2.6, -0.5)); rest = rest[~g_] if g_.any() else rest[1:]
        return erg

    def _punkte(self, g, roi):
        cx, cy, L, a = roi; f = L / 224; c, s = np.cos(a) * f, np.sin(a) * f
        M = np.array([[c, -s, cx - c * 111.5 + s * 111.5], [s, c, cy - s * 111.5 - c * 111.5]])          # Ausschnitt -> Bild
        if f > 1.5:                                                       # stark verkleinert: vorher weichzeichnen, nur im Ausschnitt
            q = M @ np.array([[0, 223, 0, 223], [0, 0, 223, 223], [1, 1, 1, 1.0]]); x0, y0 = np.maximum(q.min(1).astype(int) - 8, 0); x1, y1 = q.max(1).astype(int) + 9
            if x0 < min(x1, self.E) and y0 < min(y1, self.h): g = cv2.GaussianBlur(g[y0:y1, x0:x1], (0, 0), 0.4 * f); W = M - [[0, 0, x0], [0, 0, y0]]
            else: W = M
        else: W = M
        b = cv2.warpAffine(g, W, (224, 224), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP).astype(np.float32) / 255
        x = cv2.cvtColor(b, cv2.COLOR_GRAY2RGB)[None]        # nicht np.repeat: 0,5 ms mit gesperrtem Interpreter
        with self.sperre: lm, pr, hd, _ = self.hand.run(None, {"input_1": x})
        return lm.reshape(21, 3)[:, :2].astype(float) @ M[:, :2].T + M[:, 2], float(pr.ravel()[0]), float(hd.ravel()[0])

    @staticmethod
    def _folge(P):
        """Naechster Ausschnitt aus den Punkten (MediaPipe HandLandmarksToRect)."""
        a = _winkel(P[0], ((P[5] + P[13]) / 2 + P[9]) / 2); T = P[TEIL]; m = (T.min(0) + T.max(0)) / 2; s, c = np.sin(a), np.cos(a); D = np.array([[c, -s], [s, c]])
        q = (T - m) @ D; lo, hi = q.min(0), q.max(0); m = D @ ((lo + hi) / 2) + m; return _quader(*m, *(hi - lo), a, 2.0, -0.1)

    def run(self, img, ts):
        g = self.clahe.apply(np.ascontiguousarray(img)); R = list(self.roi)
        # Hand verloren, aber der Tracker kennt sie (aus beiden Augen): erst dort nachsehen. Rohbilder Test 2026-12-21: Treffer 88 -> 94 %, 3,5 ms
        if len(R) < 2: R += [q for q in (self._folge(np.asarray(P)) for P in self.hinweis) if all(_iou(q, r) < GLEICH for r in R)]
        if len(R) < 2: R += [q for q in self._suche(g) if all(_iou(q, r) < GLEICH for r in R)]
        erg, neu = [], []
        for r in R[:2] if len(self.roi) == 2 else R[:3]:
            if len(erg) == 2 or not 8 < r[2] < 4 * self.E: continue
            P, p, hd = self._punkte(g, r)
            if p < PRAESENZ or not np.isfinite(P).all(): continue
            f = self._folge(P)
            if any(_iou(f, q) > 0.5 and np.linalg.norm(P - Q, axis=1).mean() < 0.15 * f[2] for q, (_, Q) in zip(neu, erg)): continue   # zweimal dieselbe Hand
            neu.append(f); erg.append(("Right" if hd > 0.5 else "Left", P))
        self.roi = neu; return erg

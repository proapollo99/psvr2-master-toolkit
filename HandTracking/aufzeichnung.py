"""Testaufzeichnung (nur mit dienst.py --aufzeichnen): Kamerabild beider Augen mit erkannten Handpunkten und das VR-Spiegelbild
(SteamVR-Fenster "VR View"/Headset-Fenster) als MP4 in aufnahmen/, dazu je Video eine CSV mit der Zeit jedes Bildes.
Laeuft in eigenen Threads mit kurzer Warteschlange: ist die Platte zu langsam, werden Bilder verworfen statt den Dienst zu bremsen."""
import csv, ctypes, ctypes.wintypes as wt, os, queue, shutil, threading, time
import cv2, numpy as np

VERBINDUNGEN = [(0, 1), (1, 2), (2, 3), (3, 4), (0, 5), (5, 6), (6, 7), (7, 8), (5, 9), (9, 10), (10, 11), (11, 12),
                (9, 13), (13, 14), (14, 15), (15, 16), (13, 17), (0, 17), (17, 18), (18, 19), (19, 20)]
FARBE = {"Left": (255, 160, 40), "Right": (40, 140, 255)}    # BGR: links blau, rechts orange
FPS, MIN_FREI_GB = 30.0, 2.0
TEIL_BILDER = 1800        # neue Videodatei je 1800 Bilder (~1 min): ein harter Abbruch verliert hoechstens das letzte Teilstueck
SPIEGEL_TITEL = ("VR View", "VR-Ansicht", "Headset Window", "Headset-Fenster", "SteamVR Mirror")

class _Schreiber:
    """Ein Video + CSV, gefuettert ueber eine Warteschlange (max. 8 Bilder)."""
    def __init__(self, pfad):
        self.pfad, self.q, self.n, self.verworfen, self.w = pfad, queue.Queue(8), 0, 0, None
        self.csv = open(pfad[:-4] + ".csv", "w", newline="", encoding="utf-8"); self.cw = csv.writer(self.csv)
        self.cw.writerow(["bild", "zeit_s", "info"]); self.t = threading.Thread(target=self._lauf, daemon=True); self.t.start()
    def rein(self, bild, zeit, info=""):
        try: self.q.put_nowait((bild, zeit, info))
        except queue.Full: self.verworfen += 1
    def _lauf(self):
        while True:
            el = self.q.get()
            if el is None: break
            bild, zeit, info = el
            if self.w is not None and self.n % TEIL_BILDER == 0:              # Teilstueck fertig: abschliessen, naechstes beginnen
                self.w.release(); self.w = None
            if self.w is None:
                self.groesse = getattr(self, "groesse", (bild.shape[1], bild.shape[0])); teil = self.n // TEIL_BILDER
                datei = self.pfad if teil == 0 else self.pfad[:-4] + f"_teil{teil + 1:02d}.mp4"
                self.w = cv2.VideoWriter(datei, cv2.VideoWriter_fourcc(*"mp4v"), FPS, self.groesse)
            if (bild.shape[1], bild.shape[0]) != self.groesse: bild = cv2.resize(bild, self.groesse)
            self.w.write(bild); self.cw.writerow([self.n, f"{zeit:.4f}", info]); self.n += 1
    def zu(self):
        self.q.put(None); self.t.join(5)
        if self.w is not None: self.w.release()
        self.csv.close()
        if self.n == 0:                                                     # nichts aufgenommen: keine leere CSV liegen lassen
            try: os.remove(self.pfad[:-4] + ".csv")
            except OSError: pass

def kamerabild(g, E, found, text):
    """Graubild (h, 2E) -> BGR halbe Groesse mit Handpunkten je Auge und Statuszeile."""
    s = 0.5; b = cv2.cvtColor(cv2.resize(g, None, fx=s, fy=s, interpolation=cv2.INTER_AREA), cv2.COLOR_GRAY2BGR)
    for e in (0, 1):
        for lab, px in found[e]:
            p = (np.asarray(px)[:, :2] * s + [e * E * s, 0]).astype(int); f = FARBE.get(lab, (0, 255, 0))
            for a, c in VERBINDUNGEN: cv2.line(b, tuple(p[a]), tuple(p[c]), f, 1, cv2.LINE_AA)
            for q in p: cv2.circle(b, tuple(q), 2, f, -1, cv2.LINE_AA)
            cv2.putText(b, lab[0], tuple(p[0] + [4, 14]), cv2.FONT_HERSHEY_SIMPLEX, 0.5, f, 1, cv2.LINE_AA)
    cv2.line(b, (int(E * s), 0), (int(E * s), b.shape[0]), (80, 80, 80), 1)
    cv2.putText(b, text, (6, b.shape[0] - 8), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (0, 255, 255), 1, cv2.LINE_AA)
    return b

# --- VR-Spiegel: Fenster per PrintWindow(PW_RENDERFULLCONTENT) abgreifen (funktioniert auch verdeckt, DirectX-Inhalt) ---
_u32, _g32 = ctypes.windll.user32, ctypes.windll.gdi32

class _BMI(ctypes.Structure):
    _fields_ = [("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG), ("biPlanes", wt.WORD), ("biBitCount", wt.WORD),
                ("biCompression", wt.DWORD), ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
                ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD), ("pad", wt.DWORD * 3)]

def finde_spiegel():
    """-> (hwnd, Titel) des groessten sichtbaren SteamVR-Spiegelfensters oder (None, None)."""
    treffer = []
    @ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def cb(hwnd, _):
        if not _u32.IsWindowVisible(hwnd): return True
        n = _u32.GetWindowTextLengthW(hwnd)
        if n <= 0: return True
        t = ctypes.create_unicode_buffer(n + 1); _u32.GetWindowTextW(hwnd, t, n + 1)
        if any(k.lower() in t.value.lower() for k in SPIEGEL_TITEL):
            r = wt.RECT(); _u32.GetClientRect(hwnd, ctypes.byref(r)); treffer.append((r.right * r.bottom, hwnd, t.value))
        return True
    _u32.EnumWindows(cb, 0)
    return (max(treffer)[1], max(treffer)[2]) if treffer else (None, None)

def fenster_bild(hwnd):
    """Clientbereich als BGR-Array oder None (Fenster weg / minimiert)."""
    r = wt.RECT()
    if not _u32.GetClientRect(hwnd, ctypes.byref(r)) or r.right < 16 or r.bottom < 16: return None
    w, h = r.right, r.bottom
    hdc = _u32.GetDC(hwnd); mdc = _g32.CreateCompatibleDC(hdc); bmp = _g32.CreateCompatibleBitmap(hdc, w, h); alt = _g32.SelectObject(mdc, bmp)
    try:
        if not _u32.PrintWindow(hwnd, mdc, 1 | 2): return None              # PW_CLIENTONLY | PW_RENDERFULLCONTENT
        bi = _BMI(); bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32
        a = np.empty((h, w, 4), np.uint8)
        if _g32.GetDIBits(mdc, bmp, 0, h, a.ctypes.data_as(ctypes.c_void_p), ctypes.byref(bi), 0) != h: return None
        b = a[:, :, :3]
        if w > 1280: b = cv2.resize(b, (1280, int(h * 1280 / w)), interpolation=cv2.INTER_AREA)
        return np.ascontiguousarray(b)
    finally:
        _g32.SelectObject(mdc, alt); _g32.DeleteObject(bmp); _g32.DeleteDC(mdc); _u32.ReleaseDC(hwnd, hdc)

class Aufzeichnung:
    def __init__(self, ordner, stempel, spiegel=True, oeffne_spiegel=None):
        os.makedirs(ordner, exist_ok=True); self.ordner = ordner; self.laeuft = True; self.voll = False
        self.kam = _Schreiber(os.path.join(ordner, f"test_{stempel}_kamera.mp4")); self.spg = None
        print("Aufzeichnung Kamera ->", self.kam.pfad, flush=True)
        if spiegel:
            self.spg = _Schreiber(os.path.join(ordner, f"test_{stempel}_vr-spiegel.mp4")); self.oeffne = oeffne_spiegel
            self.ts = threading.Thread(target=self._spiegel, daemon=True); self.ts.start()
    def platz_ok(self):
        if self.voll: return False
        if shutil.disk_usage(self.ordner).free < MIN_FREI_GB * 1e9:
            self.voll = True; print(f"Aufzeichnung gestoppt: weniger als {MIN_FREI_GB} GB frei", flush=True)
        return not self.voll
    def kamera(self, g, E, found, zeit, text):
        self.zaehler = getattr(self, "zaehler", 0) + 1
        if not self.laeuft or (self.zaehler % 30 == 1 and not self.platz_ok()) or self.voll: return
        self.kam.rein(kamerabild(g, E, found, text), zeit, text)
    def _spiegel(self):
        hwnd, titel, t_such, geoeffnet, gemeldet = None, None, 0.0, -1e9, False
        while self.laeuft and not self.voll:
            t = time.perf_counter()
            if hwnd is None or not _u32.IsWindow(hwnd):
                hwnd = None
                if t - t_such > 2.0:
                    t_such = t; hwnd, titel = finde_spiegel()
                    if hwnd is None and t - geoeffnet > 10.0 and self.oeffne is not None:   # alle 10 s erneut (Headset evtl. erst spaeter aktiv)
                        geoeffnet = t
                        try: self.oeffne()
                        except Exception as ex:
                            if not gemeldet: print("VR-Spiegelfenster nicht geoeffnet:", ex, flush=True)
                    if hwnd is not None: print(f"VR-Spiegel aufgezeichnet aus Fenster '{titel}'", flush=True)
                    elif not gemeldet: gemeldet = True; print("VR-Spiegel: kein SteamVR-Spiegelfenster gefunden (VR View oeffnen)", flush=True)
                time.sleep(0.2); continue
            b = fenster_bild(hwnd)
            if b is not None: self.spg.rein(b, t)
            time.sleep(max(0.0, 1.0 / FPS - (time.perf_counter() - t)))
    def zu(self):
        self.laeuft = False
        if self.spg is not None: self.ts.join(3); self.spg.zu()
        self.kam.zu()
        for s in (self.kam, self.spg):
            if s is not None: print(f"Aufzeichnung {os.path.basename(s.pfad)}: {s.n} Bilder, verworfen {s.verworfen}", flush=True)

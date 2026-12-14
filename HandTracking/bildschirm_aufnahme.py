"""Bildschirm-Mitschnitt fuer Live-Tests (2026-12-14): nimmt den Desktop (SteamVR-/Spiel-Spiegelfenster) als MP4 auf,
damit die Darstellung im Spiel spaeter neben Kamera-Video und Tracking-Daten ausgewertet werden kann.
Aufruf: python bildschirm_aufnahme.py [Sekunden=1800] [fps=10] [Prozessname, z.B. Knux.exe]. Mit Prozessname wird nur dessen
Fenster aufgenommen (PrintWindow, auch wenn es verdeckt ist - der Desktop zeigt sonst nur das, was vorne liegt).
Ende: Zeit abgelaufen oder Datei aufnahmen\\STOP."""
import os, sys, time, datetime, numpy as np, cv2
from PIL import ImageGrab
import ctypes, ctypes.wintypes as W

U, G = ctypes.windll.user32, ctypes.windll.gdi32
def fenster_von(prozess):
    """Sichtbares Hauptfenster des Prozesses (Name wie im Task-Manager) oder None."""
    import subprocess
    pids = set()
    for z in subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {prozess}", "/FO", "CSV", "/NH"], capture_output=True, text=True).stdout.splitlines():
        f = z.strip('"').split('","')
        if len(f) > 1 and f[1].isdigit(): pids.add(int(f[1]))
    treffer = []
    @ctypes.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)
    def cb(h, _):
        pid = W.DWORD(); U.GetWindowThreadProcessId(h, ctypes.byref(pid))
        if pid.value in pids and U.IsWindowVisible(h): treffer.append(h)
        return True
    U.EnumWindows(cb, 0); return treffer[0] if treffer else None
def fensterbild(h):
    r = W.RECT(); U.GetClientRect(h, ctypes.byref(r)); w, hh = r.right, r.bottom
    if w < 16 or hh < 16: return None
    dc = U.GetDC(h); mdc = G.CreateCompatibleDC(dc); bmp = G.CreateCompatibleBitmap(dc, w, hh); G.SelectObject(mdc, bmp)
    U.PrintWindow(h, mdc, 3)                                   # PW_CLIENTONLY | PW_RENDERFULLCONTENT (DirectX-Fenster)
    buf = ctypes.create_string_buffer(w * hh * 4)
    class BI(ctypes.Structure): _fields_ = [("a", W.DWORD), ("w", W.LONG), ("h", W.LONG), ("p", W.WORD), ("b", W.WORD), ("c", W.DWORD), ("s", W.DWORD), ("x", W.LONG), ("y", W.LONG), ("u", W.DWORD), ("i", W.DWORD)]
    bi = BI(40, w, -hh, 1, 32, 0, 0, 0, 0, 0, 0); G.GetDIBits(mdc, bmp, 0, hh, buf, ctypes.byref(bi), 0)
    G.DeleteObject(bmp); G.DeleteDC(mdc); U.ReleaseDC(h, dc)
    return np.frombuffer(buf, np.uint8).reshape(hh, w, 4)[:, :, :3].copy()

HIER = os.path.dirname(os.path.abspath(__file__)); AUF = os.path.join(HIER, "aufnahmen")
dauer = float(sys.argv[1]) if len(sys.argv) > 1 else 1800.0
fps = float(sys.argv[2]) if len(sys.argv) > 2 else 10.0
prozess = sys.argv[3] if len(sys.argv) > 3 else None
ziel = os.path.join(AUF, f"bildschirm_{datetime.datetime.now():%Y-%m-%d_%H%M%S}.mp4")
vw = None; t0 = time.perf_counter(); n = 0
try:
    while time.perf_counter() - t0 < dauer and not os.path.exists(os.path.join(AUF, "STOP")):
        t = time.perf_counter()
        h = fenster_von(prozess) if prozess else None
        img = fensterbild(h) if h else None
        if img is None: img = cv2.cvtColor(np.asarray(ImageGrab.grab(all_screens=True)), cv2.COLOR_RGB2BGR)
        img = cv2.resize(img, (1280, int(1280 * img.shape[0] / img.shape[1]) // 2 * 2), interpolation=cv2.INTER_AREA)
        if vw is not None and img.shape[:2] != groesse: img = cv2.resize(img, (groesse[1], groesse[0]))
        groesse = img.shape[:2]
        if vw is None: vw = cv2.VideoWriter(ziel, cv2.VideoWriter_fourcc(*"mp4v"), fps, (img.shape[1], img.shape[0]))
        cv2.putText(img, f"{datetime.datetime.now():%H:%M:%S.%f}"[:-4], (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 255, 255), 1)
        vw.write(img); n += 1
        time.sleep(max(0.0, 1.0 / fps - (time.perf_counter() - t)))
finally:
    if vw is not None: vw.release()
    print(f"{n} Bilder -> {ziel}")

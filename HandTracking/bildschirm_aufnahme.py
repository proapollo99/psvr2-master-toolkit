"""Bildschirm-Mitschnitt fuer Live-Tests (2026-12-14): nimmt den Desktop (SteamVR-/Spiel-Spiegelfenster) als MP4 auf,
damit die Darstellung im Spiel spaeter neben Kamera-Video und Tracking-Daten ausgewertet werden kann.
Aufruf: python bildschirm_aufnahme.py [Sekunden=1800] [fps=10]. Ende: Zeit abgelaufen oder Datei aufnahmen\\STOP."""
import os, sys, time, datetime, numpy as np, cv2
from PIL import ImageGrab

HIER = os.path.dirname(os.path.abspath(__file__)); AUF = os.path.join(HIER, "aufnahmen")
dauer = float(sys.argv[1]) if len(sys.argv) > 1 else 1800.0
fps = float(sys.argv[2]) if len(sys.argv) > 2 else 10.0
ziel = os.path.join(AUF, f"bildschirm_{datetime.datetime.now():%Y-%m-%d_%H%M%S}.mp4")
vw = None; t0 = time.perf_counter(); n = 0
try:
    while time.perf_counter() - t0 < dauer and not os.path.exists(os.path.join(AUF, "STOP")):
        t = time.perf_counter()
        img = cv2.cvtColor(np.asarray(ImageGrab.grab(all_screens=True)), cv2.COLOR_RGB2BGR)
        img = cv2.resize(img, (img.shape[1] // 2, img.shape[0] // 2), interpolation=cv2.INTER_AREA)
        if vw is None: vw = cv2.VideoWriter(ziel, cv2.VideoWriter_fourcc(*"mp4v"), fps, (img.shape[1], img.shape[0]))
        cv2.putText(img, f"{datetime.datetime.now():%H:%M:%S.%f}"[:-4], (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 255, 255), 1)
        vw.write(img); n += 1
        time.sleep(max(0.0, 1.0 / fps - (time.perf_counter() - t)))
finally:
    if vw is not None: vw.release()
    print(f"{n} Bilder -> {ziel}")

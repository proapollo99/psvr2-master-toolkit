"""Live-Bilder aller vier PSVR2-Kameras aus dem Eigenbau-Treiber (Gegenstück: four_cameras.h).

  with Kamera4() as k:
      bild = k.warte()          # .bilder[4][640][640]: unten links, unten rechts, oben links, oben rechts
      k.kalibrierung            # Sonys Werte für die verzerrten 1016er-Bilder, NICHT für diese hier

Die Bilder kommen vom Headset schon entzerrt. Gemessen am 2026-12-23 für die beiden unteren Kameras: Lochkamera mit
LOCHKAMERA (f, cx, cy) in Pixeln, Rest 0,4 px; die oberen passen ungefähr dazu (f 346-359, Rest 0,5-1,4 px). Die Blickrichtung ist gegenüber Sonys Kalibrierung gedreht (rund 15 Grad
seitlich und 15 Grad nach oben/unten), eine Lage der Kameras zum Kopf (Extrinsik) für diese Bilder fehlt noch.

Solange das Objekt offen ist, liefert das Headset vier Bilder; die SteamVR-Kamera (Durchsicht) steht so lange
und kommt etwa 2 Sekunden nach dem Schließen zurück (auch wenn das Programm abstürzt).

  python kamera4.py [Datei.png]   5 Sekunden messen und ein Bild speichern
"""
import ctypes, mmap, struct, sys, threading, time
from dataclasses import dataclass

import numpy as np

NAME, VERSION, SEITE, PLAETZE = r"Local\PSVR2Tools_VierKameras", 1, 640, 4
KOPF, PLATZKOPF = 4096, 64
PLATZ = PLATZKOPF + 4 * SEITE * SEITE
LOCHKAMERA = 349.0, 320.0, 320.0
_k32 = ctypes.WinDLL("kernel32", use_last_error=True)
_k32.OpenFileMappingW.restype = ctypes.c_void_p
_k32.CloseHandle.argtypes = [ctypes.c_void_p]
_k32.GetTickCount64.restype = ctypes.c_uint64


@dataclass
class Bild:
    nummer: int
    zeitstempel: int        # Headset-Uhr in µs
    zeit: float             # Aufnahmezeit, vergleichbar mit time.perf_counter()
    bilder: np.ndarray      # (4, 640, 640) uint8, eigene Kopie


def lies_kalibrierung(b):
    """Vier Einträge ab 0x18, Aufbau wie CameraConfigData im Treiber."""
    aus = {}
    for i in range(4):
        cam, breite, hoehe, *w = struct.unpack_from("<IHH9f20d", b, 0x18 + i * 228)
        if cam < 4 and w[0] > 0:
            aus[cam] = dict(breite=breite, hoehe=hoehe, fx=w[0], fy=w[4], cx=w[2], cy=w[5], p=w[9:])
    return aus


class Kamera4:
    def __init__(self):
        h = _k32.OpenFileMappingW(4, False, NAME)       # nur prüfen: mmap würde den Speicher sonst selbst anlegen
        if not h:
            raise RuntimeError("Treiber mit Vier-Kamera-Zugriff läuft nicht (SteamVR gestartet?)")
        self._m = mmap.mmap(-1, KOPF + PLAETZE * PLATZ, tagname=NAME)
        _k32.CloseHandle(h)
        if struct.unpack_from("<I", self._m, 0)[0] != VERSION:
            raise RuntimeError("Treiber und kamera4.py passen nicht zusammen")
        self._freq = ctypes.c_int64()
        _k32.QueryPerformanceFrequency(ctypes.byref(self._freq))
        self._letzte = struct.unpack_from("<I", self._m, 4)[0]     # alte Bilder nicht ausliefern
        self._ende = threading.Event()
        self._melde()
        self._t = threading.Thread(target=self._anfordern, daemon=True)
        self._t.start()

    def _melde(self):
        struct.pack_into("<Q", self._m, 8, _k32.GetTickCount64())

    def _anfordern(self):
        while not self._ende.wait(0.5):
            self._melde()

    @property
    def kalibrierung(self):
        return lies_kalibrierung(self._m[64:64 + 0x800])

    def neuestes(self):
        """Neuestes Bild oder None, wenn seit dem letzten Aufruf keines dazukam."""
        n = struct.unpack_from("<I", self._m, 4)[0]
        if n == self._letzte:
            return None
        o = KOPF + (n % PLAETZE) * PLATZ
        nummer, stempel, ticks = struct.unpack_from("<IIQ", self._m, o)
        bilder = np.frombuffer(self._m[o + PLATZKOPF:o + PLATZ], np.uint8).reshape(4, SEITE, SEITE)
        if nummer != n or struct.unpack_from("<I", self._m, o)[0] != n:
            return None         # beim Kopieren überschrieben: der nächste Aufruf holt ein neueres
        self._letzte = n
        return Bild(n, stempel, ticks / self._freq.value, bilder)

    def warte(self, sekunden=3.0):
        ende = time.perf_counter() + sekunden
        while (b := self.neuestes()) is None:
            if time.perf_counter() > ende:
                raise TimeoutError("keine Bilder vom Headset (eingeschaltet und verbunden?)")
            time.sleep(0.001)
        return b

    def close(self):
        self._ende.set()
        self._t.join()
        self._m.close()

    __enter__ = lambda self: self
    __exit__ = lambda self, *_: self.close()


def main():
    import cv2
    with Kamera4() as k:
        erstes = b = k.warte()
        alter, bilder = [], 1
        while b.zeitstempel - erstes.zeitstempel & 0xFFFFFFFF < 5_000_000:
            b = k.warte()
            bilder += 1
            alter.append(time.perf_counter() - b.zeit)
        dauer = (b.zeitstempel - erstes.zeitstempel & 0xFFFFFFFF) / 1e6
        print(f"{(bilder - 1) / dauer:.1f} Bilder/s, verpasst {b.nummer - erstes.nummer + 1 - bilder}, "
              f"Alter beim Lesen im Mittel {1000 * np.median(alter):.1f} ms, Kalibrierung für Kameras {sorted(k.kalibrierung)}")
    if len(sys.argv) > 1:
        i = b.bilder
        cv2.imencode(".png", np.vstack([np.hstack(i[:2]), np.hstack(i[2:])]))[1].tofile(sys.argv[1])


if __name__ == "__main__":
    main()

"""Integrationstest des Dienstes ohne Headset: OpenVR und MediaPipe werden nachgebildet, die Hauptschleife laeuft echt
und schreibt den Feed; der Test liest das Shared Memory wie der Treiber (Seqlock, Layout V3) und prueft die Werte.
Aufruf: python test_dienst.py"""
import ctypes, mmap, os, struct, sys, tempfile, time, types, numpy as np
sys.argv = ["x", "haende"]
import abnahme as A                    # synthetische Haende + Projektion
import dienst, steuerung, geom
from retarget import m2q, q2m

T_CAM = [np.array(t) for t in np.load("aufnahmen/roh1/kamera_T.npy")]

def m34(M):
    m = types.SimpleNamespace(m=[[float(M[r][c]) for c in range(4)] for r in range(3)]); return m
def pose(M, ok=True, v=(0, 0, 0), w=(0, 0, 0)):
    return types.SimpleNamespace(bPoseIsValid=ok, mDeviceToAbsoluteTracking=m34(M), vVelocity=types.SimpleNamespace(v=list(v)), vAngularVelocity=types.SimpleNamespace(v=list(w)))

SZENE = {"t": lambda: 3.0}                               # Szenenzeit fuer hand_wahr (Standard: ruhige Haende)

class FakeVR:
    """Nachbildung der benutzten OpenVR-Aufrufe. Geraete: 0 HMD, 3 Controller links, 4 Controller rechts, 5/6 unsere Haende."""
    def __init__(self, ctrl=True, fehler_bei=()): self.t0 = time.perf_counter(); self.ctrl = ctrl; self.fehler_bei = set(fehler_bei); self.bild = 0
    def kopf(self): return np.hstack([np.eye(3), [[0], [1.6], [0]]])
    def getDeviceToAbsoluteTrackingPose(self, uni, pred, n):
        out = [pose(np.hstack([np.eye(3), [[0], [0], [0]]]), False) for _ in range(n)]; out[0] = pose(self.kopf())
        if self.ctrl and n > 4:
            for s, i in ((0, 3), (1, 4)):
                _, Rw, pw, _ = A.hand_wahr(s, SZENE["t"]()); Rm = A.rot(0.4, -0.2, 0.3); pm = np.array([0, 0.03, 0.06])
                Rc = Rw @ Rm.T; out[i] = pose(np.hstack([Rc, (pw - Rc @ pm)[:, None]]))
        return out
    def getRawZeroPoseToStandingAbsoluteTrackingPose(self): return m34(np.hstack([np.eye(3), np.zeros((3, 1))]))
    def getArrayTrackedDeviceProperty(self, dev, prop, tag, arr, size):
        for i in range(2):
            for r in range(3):
                for c in range(4): arr[i].m[r][c] = T_CAM[i][r][c]
    def getTrackedDeviceClass(self, i): return 2 if i in (3, 4, 5, 6) else 0
    def getStringTrackedDeviceProperty(self, i, p): return "psvr2hands" if i in (5, 6) else "playstation_vr2"
    def getControllerRoleForTrackedDeviceIndex(self, i): return {3: 1, 4: 2, 5: 1, 6: 2}.get(i, 0)
    def getInt32TrackedDeviceProperty(self, i, p): return 0
    ab = None                                             # (von, bis) Sekunden: Headset abgesetzt -> Standby, Kamera liefert nichts
    def abgesetzt(self): return FakeVR.ab is not None and FakeVR.ab[0] <= time.perf_counter() - self.t0 < FakeVR.ab[1]
    def getTrackedDeviceActivityLevel(self, i): return 3 if self.abgesetzt() else 1

class FakeCam:
    stall_nach = None                                     # Videostrom haengt nach so vielen Bildern (bis neu angefordert)
    def __init__(self, vr): self.vr = vr; self.seq = 0; self.anforderungen = 0
    def getCameraFrameSize(self, hmd, typ): return 2032, 1016, 2032 * 1016 * 4
    def acquireVideoStreamingService(self, hmd): self.anforderungen += 1; FakeCam.letzte = self; return self.anforderungen
    def releaseVideoStreamingService(self, h): pass
    def getVideoStreamFrameBuffer(self, h, typ, buf, size):
        if buf is not None: return self.kopf()                 # Bild holen: gleiche Nummer wie eben abgefragt
        time.sleep(0.028)
        if self.vr.abgesetzt() or (FakeCam.stall_nach is not None and self.seq >= FakeCam.stall_nach and self.anforderungen == 1):
            if self.seq % 2: raise RuntimeError("VRTrackedCameraError_NoFrameAvailable (Test)")
        else: self.seq += 1
        return self.kopf()
    def kopf(self):
        qpc = ctypes.c_int64(); ctypes.windll.kernel32.QueryPerformanceCounter(ctypes.byref(qpc))
        f = ctypes.c_int64(); ctypes.windll.kernel32.QueryPerformanceFrequency(ctypes.byref(f))
        exp = int(qpc.value - 0.02 * f.value)
        return types.SimpleNamespace(nFrameSequence=self.seq, ulFrameExposureTime=exp, trackedDevicePose=pose(self.vr.kopf()))

class FakeAuge:
    """Liefert verrauschte Projektionen der synthetischen Haende (Szene: ruhig, dann Pinch, dann linke Geste)."""
    rng = np.random.default_rng(3); t0 = None; modus = "ruhig"
    def __init__(self, E, h): self.e = FakeAuge.nr % (4 if geom.LOCH else 2); FakeAuge.nr += 1     # festes Auge (umschalten war bei parallelen Threads vertauscht)
    nr = 0
    def run(self, img, ts):
        e = self.e
        out = []
        if FakeAuge.leer: return out
        for s, lab in ((0, "Left"), (1, "Right")):
            name, Rw, pw, W = A.hand_wahr(s, SZENE["t"]())
            if FakeAuge.modus == "geste" and s == 0:                      # links: Daumenspitze an kleinen Finger
                L = A.beuge("left", [(0.3, 0.3, 0.2), (0, 0, 0), (0, 0, 0), (0, 0, 0), (0.6, 0.7, 0.4)]); L[4] = L[20] + (L[4] - L[20]) * 0.15
                W = (L - L[0]) @ Rw.T + pw
            Ph = W - np.array([0, 1.6, 0])
            px = (geom.projiziere if geom.LOCH else A.projiziere)(e, Ph)
            if geom.LOCH and not ((px > 0) & (px < 640)).all(): continue          # 640er Kamera sieht die Hand nicht
            out.append((lab, px + FakeAuge.rng.normal(0, 0.5, (21, 2))))
        if FakeAuge.ausfall and FakeAuge.rng.random() < 0.5: raise RuntimeError("MediaPipe-Ausfall (Test)")
        return out
FakeAuge.ausfall = False; FakeAuge.leer = False

TEST_FEED = f"Local\\PSVR2HandTrackingFeedTest{os.getpid()}"   # nie den Live-Feed des Treibers beschreiben (Schlusstest: 'dunkel'-Testhaende in SteamVR)

def lies_feed():
    mm = mmap.mmap(-1, dienst.FEED_SIZE, tagname=TEST_FEED)
    for _ in range(20):
        s1 = struct.unpack_from("<I", mm, 8)[0]
        if s1 & 1: continue
        raw = bytes(mm[:dienst.FEED_SIZE]); s2 = struct.unpack_from("<I", mm, 8)[0]
        if s1 == s2: break
    magic, ver, seq, flags, ts = struct.unpack_from("<IIIId", raw, 0); hands = []
    for k in range(2):
        o = 24 + k * 1036; valid, pinch, grip, hf = struct.unpack_from("<IffI", raw, o)
        hands.append(dict(valid=valid, pinch=pinch, grip=grip, hflags=hf, pos=np.array(struct.unpack_from("<3f", raw, o + 16)), quat=np.array(struct.unpack_from("<4f", raw, o + 28))))
    return dict(magic=magic, ver=ver, seq=seq, flags=flags, ts=ts, hands=hands, mm=mm)

def lauf(sekunden, modus, aussehen="quest3", ctrl=True, ausfall=False, geste=False, stall=None, ab=None, extra=()):
    vr = FakeVR(ctrl); ov = dienst.openvr; FakeAuge.nr = 0
    fake = types.SimpleNamespace(**{k: getattr(ov, k) for k in dir(ov) if k.startswith(("k_", "Tracked", "Prop_", "VRApplication", "TrackingUniverse"))})
    fake.init = lambda *a: vr; fake.shutdown = lambda: None; fake.VRTrackedCamera = lambda: FakeCam(vr); fake.HmdMatrix34_t = ov.HmdMatrix34_t
    FakeVR.ab = ab; FakeCam.stall_nach = stall; dienst.openvr = fake; dienst.Auge = FakeAuge; FakeAuge.ausfall = ausfall; FakeAuge.modus = "geste" if geste else "ruhig"
    d = tempfile.mkdtemp(); steuerung.DATEI = os.path.join(d, "e.json"); steuerung.Beobachter.__init__.__defaults__ = (steuerung.DATEI,); steuerung.lade.__defaults__ = (steuerung.DATEI,); steuerung.speichere.__defaults__ = (steuerung.DATEI,)   # echte einstellungen.json nicht anfassen
    dienst.AUFNAHMEN = d                                                          # Mitschnitt in den Temp-Ordner, echte Aufnahmen nie ueberschreiben
    letzte = {}
    import threading
    def beobachte():
        t = time.time()
        while time.time() - t < sekunden - 0.3:
            time.sleep(0.1)
            try: letzte["f"] = lies_feed()
            except Exception: pass
    th = threading.Thread(target=beobachte); th.start()
    lauf.ordner = d
    try: dienst.main([str(sekunden), "--modus", modus, "--aussehen", aussehen, "--feed", TEST_FEED, "--erkennung", "mediapipe", *extra, *(() if "--kamera4" in extra else ("--bc4",))])   # nie die echten Headset-Kameras
    finally: dienst.openvr = ov
    th.join(); return letzte.get("f"), steuerung.lade()

if __name__ == "__main__":
    f, _ = lauf(4, "haende", "dunkel", ctrl=False)
    assert f and f["magic"] == 0x31544850 and f["ver"] == 3 and f["flags"] == (2 << 8), f
    for k, h in enumerate(f["hands"]):
        _, Rw, pw, _ = A.hand_wahr(k, 3.0)
        assert h["valid"] == 1 and h["hflags"] & 0xFFFF == 0 and h["hflags"] >> 16 < 6 and np.linalg.norm(h["pos"] - pw) < 0.02, (k, h)
    print("OK Hand-Modus: Feed V3, Flags, Posen im Treiberraum (Fehler mm):", [round(float(np.linalg.norm(h["pos"] - A.hand_wahr(k, 3.0)[2])) * 1000, 1) for k, h in enumerate(f["hands"])])
    f, _ = lauf(4, "controller")
    assert f["flags"] == 1, f["flags"]
    for k, h in enumerate(f["hands"]):
        assert h["hflags"] & 0xFFFF == ((3 + k + 1) | 0x100), hex(h["hflags"])
        assert np.linalg.norm(h["pos"] - [0, 0.03, 0.06]) < 0.01, h["pos"]          # gelernter Versatz = Wahrheit
        Rm = A.rot(0.4, -0.2, 0.3); ang = np.degrees(2 * np.arccos(min(1, abs(float(h["quat"] @ m2q(Rm))))))
        assert ang < 2.0, ang
    print("OK Controller-Modus: Index, Versatz gelernt (Fehler mm):", [round(float(np.linalg.norm(h["pos"] - [0, 0.03, 0.06])) * 1000, 1) for h in f["hands"]])
    f, _ = lauf(3, "controller", ctrl=False)
    assert all(h["hflags"] & 0xFFFF == 0 and h["valid"] == 1 for h in f["hands"]); print("OK Controller-Modus ohne Controller: Rueckfall auf Kamerapose")
    import glob, handposen, steuerung as st_                                       # Controller bewegt, Kamera sieht keine Hand: Griffhand am Controller
    t_g = time.perf_counter(); SZENE["t"] = lambda: 20.6 + 0.35 * (time.perf_counter() - t_g); FakeAuge.leer = True
    f, _ = lauf(4, "haende", ab=None, extra=("--aufzeichnen",))
    for k, h in enumerate(f["hands"]):
        assert h["valid"] == 1 and h["hflags"] == ((3 + k + 1) | 0x100 | (handposen.GREIFEN << 16)) and h["pinch"] == h["grip"] == 0, hex(h["hflags"])
        assert np.allclose(h["pos"], st_.griff_versatz(k)[0], atol=1e-5), h["pos"]
    n_auf = len(glob.glob(os.path.join(lauf.ordner, "*_kamera*.mp4"))); assert n_auf, "getragen: Kamerabild wird aufgezeichnet"
    alt_l = FakeVR.getTrackedDeviceActivityLevel; FakeVR.getTrackedDeviceActivityLevel = lambda self, i: 0      # liegt da (Idle), Kamera laeuft weiter
    SZENE["t"] = lambda: 3.0; f, _ = lauf(4, "haende", extra=("--aufzeichnen",)); FakeVR.getTrackedDeviceActivityLevel = alt_l; FakeAuge.leer = False
    assert not any(h["valid"] for h in f["hands"]), "liegender Controller ohne Hand darf keine Hand zeigen"
    assert not glob.glob(os.path.join(lauf.ordner, "*_kamera*.mp4")), "abgesetztes Headset darf den Raum nicht filmen"
    print("OK Griffhand am bewegten Controller; abgesetztes Headset zeichnet kein Kamerabild auf")
    f, _ = lauf(4, "haende", ausfall=True)
    assert f is not None; print("OK Dienst ueberlebt Detektor-Ausnahmen (Feed laeuft weiter, seq", f["seq"], ")")
    f, e = lauf(5, "haende", geste=True)
    assert e["modus"] == "controller", e; print("OK Geste schaltet Modus um ->", e["modus"])
    f, _ = lauf(4, "haende")                                                     # Controller liegt still neben ruhiger Hand: keine Kopplung
    assert not f["flags"] & 1 and all(h["hflags"] & 0x100 == 0 for h in f["hands"]), [hex(h["hflags"]) for h in f["hands"]]
    print("OK Hand-Modus: stillliegender Controller koppelt nicht (Headset-Test 2026-12-12)")
    t_start = time.perf_counter(); SZENE["t"] = lambda: 20.6 + 0.35 * (time.perf_counter() - t_start)   # Hand bewegt den Controller mit
    f, _ = lauf(5, "haende")                                                     # Controller vorhanden: automatische Kopplung
    SZENE["t"] = lambda: 3.0
    assert f["flags"] & 1 and all(h["hflags"] & 0xFFFF == ((3 + k + 1) | 0x100) for k, h in enumerate(f["hands"])), [hex(h["hflags"]) for h in f["hands"]]
    print("OK Hand-Modus mit Controllern am Handgelenk: automatisch gekoppelt (Versatz mm):", [round(float(np.linalg.norm(h["pos"] - [0, 0.03, 0.06])) * 1000, 1) for h in f["hands"]])
    f, _ = lauf(9, "haende", ctrl=False, stall=40)   # 9 s: auch bei langsamer CPU (nachts ~10 Bilder/s) Zeit fuer Neuanforderung
    assert FakeCam.letzte.anforderungen >= 2 and f["hands"][0]["valid"] == 1, (FakeCam.letzte.anforderungen, f["hands"][0]["valid"])
    print("OK Videostrom haengt -> neu angefordert (", FakeCam.letzte.anforderungen, "Anforderungen), Haende wieder da")
    f, _ = lauf(7, "haende", ctrl=False, ab=(1.5, 4.5))                          # Headset 3 s abgesetzt: warten statt Dauer-Neuanforderung
    assert FakeCam.letzte.anforderungen <= 2 and f["hands"][0]["valid"] == 1, (FakeCam.letzte.anforderungen, f["hands"][0]["valid"])
    print("OK Headset abgesetzt -> gewartet,", FakeCam.letzte.anforderungen, "Anforderungen insgesamt, Haende danach wieder da")
    # Testaufzeichnung: Kamera-Video mit Handpunkten + CSV; VR-Spiegel ohne SteamVR-Fenster -> leer, Dienst laeuft weiter
    import cv2, csv as _csv
    f, _ = lauf(3, "haende", ctrl=False, extra=["--aufzeichnen"])
    vids = sorted(x for x in os.listdir(lauf.ordner) if x.endswith("_kamera.mp4"))
    assert len(vids) == 1, os.listdir(lauf.ordner)
    v = cv2.VideoCapture(os.path.join(lauf.ordner, vids[0])); n = int(v.get(cv2.CAP_PROP_FRAME_COUNT)); ok, b = v.read(); v.release()
    zeilen = list(_csv.reader(open(os.path.join(lauf.ordner, vids[0][:-4] + ".csv"), encoding="utf-8")))
    assert ok and n >= 15 and len(zeilen) - 1 == n and b.shape[1] == 1016, (ok, n, len(zeilen), None if b is None else b.shape)
    farbig = int(((b[:, :, 2].astype(int) - b[:, :, 0]) > 80).sum() + ((b[:, :, 0].astype(int) - b[:, :, 2]) > 80).sum())
    assert farbig > 200, farbig                                                   # Handpunkte eingezeichnet
    assert all(h["valid"] == 1 for h in f["hands"]), "Dienst lief mit Aufzeichnung nicht normal"
    print("OK Testaufzeichnung: Kamera-Video", n, "Bilder", b.shape[1], "x", b.shape[0], ", Handpunkte im Bild:", farbig, "farbige Pixel")
    # Teilstuecke (harter Abbruch verliert hoechstens eins) + STOP-Datei beendet sauber, Mitschnitt gesichert
    import aufzeichnung, threading as _th
    alt_teil = aufzeichnung.TEIL_BILDER; aufzeichnung.TEIL_BILDER = 20
    vorher = getattr(lauf, "ordner", None)
    def stopper():
        for x in range(100):                                                    # erst den Ordner DIESES Laufs abwarten
            if getattr(lauf, "ordner", None) not in (None, vorher): break
            time.sleep(0.05)
        time.sleep(3.0); open(os.path.join(lauf.ordner, "STOP"), "w").close()
    st = _th.Thread(target=stopper, daemon=True); t_start = time.perf_counter(); st.start(); ende = {}
    orig_main = dienst.main
    def main_mit_zeit(*a, **k):
        try: return orig_main(*a, **k)
        finally: ende["t"] = time.perf_counter()
    dienst.main = main_mit_zeit
    try: f, _ = lauf(20, "haende", ctrl=False, extra=["--aufzeichnen"])
    finally: dienst.main = orig_main
    dauer = ende["t"] - t_start
    aufzeichnung.TEIL_BILDER = alt_teil
    dateien = os.listdir(lauf.ordner); teile = [x for x in dateien if x.endswith(".mp4") and "kamera" in x]
    assert dauer < 15, f"STOP-Datei wirkte nicht ({dauer:.1f} s)"
    assert "STOP" not in dateien and any(x.startswith("mitschnitt_") and x.endswith(".pkl") for x in dateien), dateien
    assert len(teile) >= 2 and all(cv2.VideoCapture(os.path.join(lauf.ordner, x)).read()[0] for x in teile), teile
    print("OK STOP-Datei: sauber beendet nach", round(dauer, 1), "s, Mitschnitt gesichert, Video in", len(teile), "lesbaren Teilstuecken")
    # --kamera4: 640er Lochkamera-Bilder aus dem Vier-Kamera-Treiber (nachgebildet); ohne Treiber Rueckfall auf den SteamVR-Kamerastrom
    class FakeK4:
        fehlt = False
        def __init__(self):
            if FakeK4.fehlt: raise RuntimeError("Treiber mit Vier-Kamera-Zugriff laeuft nicht (Test)")
            self.n = 0; self.t = 0.0; FakeK4.offen = True
        def neuestes(self):
            if time.perf_counter() - self.t < 0.017: return None
            self.t = time.perf_counter(); self.n += 1
            return types.SimpleNamespace(nummer=self.n, zeit=self.t - 0.02, bilder=np.zeros((4, 640, 640), np.uint8))
        def close(self): FakeK4.offen = False
    sys.modules["kamera4"] = types.SimpleNamespace(Kamera4=FakeK4, SEITE=640)
    try:
        f, _ = lauf(4, "haende", "dunkel", ctrl=False, extra=["--kamera4"])
        assert geom.LOCH and len(geom.T) == 4 and not FakeK4.offen, "Lochkamera aktiv, Treiber-Zugriff wieder geschlossen"
        fehler = [float(np.linalg.norm(h["pos"] - A.hand_wahr(k, 3.0)[2])) for k, h in enumerate(f["hands"])]
        assert all(h["valid"] == 1 for h in f["hands"]) and max(fehler) < 0.02, (fehler, [h["valid"] for h in f["hands"]])
        print("OK --kamera4: beide Haende ueber die 640er Kameras (Fehler mm):", [round(x * 1000, 1) for x in fehler])
        geom.LOCH = None; FakeK4.fehlt = True
        f, _ = lauf(3, "haende", ctrl=False, extra=["--kamera4"])
        assert geom.LOCH is None and len(geom.T) == 2 and all(h["valid"] == 1 for h in f["hands"]), "Rueckfall auf BC4"
        print("OK --kamera4 ohne Vier-Kamera-Treiber: Rueckfall auf den SteamVR-Kamerastrom")
        assert dienst.argumente([]).kamera4 and not dienst.argumente(["--bc4"]).kamera4; print("OK Standard: vier Kameras, --bc4 schaltet zurueck")
    finally: geom.LOCH = None; sys.modules.pop("kamera4", None)
    import json; d = tempfile.mkdtemp(); pf = os.path.join(d, "a.json")
    for wert, soll in ((0.7, 0.7), (2.0, 0.60), (True, 0.60), ("0.7", 0.60), (0.45, 0.45)):
        open(pf, "w").write(json.dumps({"armlaenge": wert})); assert steuerung.lade(pf)["armlaenge"] == soll, (wert, steuerung.lade(pf))
    print("OK armlaenge: nur 0,45-0,90 m, sonst Standard 0,60")
    for wert, soll in ((True, True), (1, False), ("ja", False)):
        open(pf, "w").write(json.dumps({"kreuzen": wert})); assert steuerung.lade(pf)["kreuzen"] is soll, wert
    print("OK kreuzen: nur true/false, Standard aus")
    print("ALLE DIENST-TESTS BESTANDEN")

"""Gefuehrter Live-Test im Headset: Dienst + VR-Spiegel laufen schon oder werden hier gestartet, Ansagen fuehren durch die Schritte.
Nimmt nur Kamera (Dienst) und VR-Bild auf, nie den Desktop. Schritte mit Zeitstempel -> aufnahmen/live_<Zeit>.csv
Aufruf: live_test.py [--ohne-spiel]"""
import ctypes, csv, os, subprocess, sys, time, openvr
from datetime import datetime
import dienst
HIER = os.path.dirname(os.path.abspath(__file__)); AUF = os.path.join(HIER, "aufnahmen"); PY = sys.executable
SCHRITTE = [("Handruecken", "Halte beide Hände mit gespreizten Fingern vor dich, Handrücken zu dir. Mach langsam Fäuste und wieder auf.", 14),
            ("Handflaeche", "Dreh jetzt die Handflächen zu dir. Mach wieder langsam Fäuste und wieder auf.", 16),
            ("Pinch", "Jetzt der Pinch-Griff. Daumen und Zeigefinger zusammen und wieder auf, mehrmals, mit beiden Händen.", 16),
            ("PinchFlaeche", "Nochmal Pinch, aber mit den Handflächen zu dir.", 14),
            ("Einzelfinger", "Beuge jetzt jeden Finger einzeln, erst links, dann rechts.", 22),
            ("Haengen", "Lass die Arme locker hängen und heb sie dann wieder. Dreimal.", 20),
            ("Schnell", "Beweg beide Hände schnell hin und her, auf und ab.", 12),
            ("Kreuzen", "Kreuze die Hände langsam und nimm sie wieder auseinander. Zweimal.", 14),
            ("KreuzenSchnell", "Und jetzt schnell kreuzen und wieder auseinander, mehrmals.", 12),
            ("Kopf", "Halte die Hände still und beweg nur den Kopf, nach links, rechts, oben und unten.", 12),
            ("Controller", "Nimm beide Controller in die Hände und beweg sie. Schau, ob die Hände daran sitzen.", 25),
            ("Ablegen", "Leg die Controller wieder ab und zeig beide Hände.", 12)]

def valid():
    import mmap, struct
    mm = mmap.mmap(-1, dienst.FEED_SIZE, tagname=dienst.FEED_NAME); raw = mm.read(dienst.FEED_SIZE)
    return [struct.unpack_from("<I", raw, 24 + k * 1036)[0] == 1 for k in (0, 1)]

def sage(t): subprocess.run([PY, os.path.join(HIER, "ansage.py"), t], capture_output=True)

def treiber_da(vs):
    """Beide Handgeraete des Treibers psvr2hands in SteamVR? (2026-12-19: Treiber war abgeschaltet, der Test lief ins Leere)"""
    sn = [vs.getStringTrackedDeviceProperty(i, openvr.Prop_SerialNumber_String) for i in range(openvr.k_unMaxTrackedDeviceCount) if vs.isTrackedDeviceConnected(i) or vs.getTrackedDeviceClass(i)]
    return {"PSVR2HAND_LEFT", "PSVR2HAND_RIGHT"} <= set(sn)

def treiber_geladen():
    """Vor dem Dienststart: der Treiber legt den Speicherbereich an, die Haende meldet er erst bei laufendem Dienst an."""
    import ctypes
    k = ctypes.WinDLL("kernel32"); k.OpenFileMappingW.restype = ctypes.c_void_p; h = k.OpenFileMappingW(4, False, dienst.FEED_NAME)
    if h: k.CloseHandle(ctypes.c_void_p(h))
    return bool(h)

def warte(vs, s):
    """Warten und dabei SteamVR-Ende erkennen: sonst beendet SteamVR dieses Skript hart und der Dienst bleibt ohne Aufsicht."""
    ev = openvr.VREvent_t(); t0 = time.time()
    while True:
        while vs.pollNextEvent(ev):
            if ev.eventType == openvr.VREvent_Quit: vs.acknowledgeQuit_Exiting(); raise RuntimeError("SteamVR wird beendet")
        if time.time() - t0 >= s: return
        time.sleep(0.1)

def main():
    stempel = datetime.now().strftime("%Y-%m-%d_%H%M%S"); stop = os.path.join(AUF, "STOP")
    if os.path.exists(stop): os.remove(stop)
    vs = openvr.init(openvr.VRApplication_Background)
    if pid := dienst.spiel_laeuft(): print(f"VR-Spiel laeuft (Prozess {pid}) - Test nicht gestartet"); openvr.shutdown(); return 3
    if not treiber_geladen(): print("Treiber psvr2hands ist in SteamVR nicht aktiv - Test nicht gestartet"); openvr.shutdown(); return 2
    log = open(os.path.join(AUF, f"live_{stempel}_dienst.log"), "w")
    d = subprocess.Popen([PY, "-u", "dienst.py", "900", "--aufzeichnen", "--roh", "--erkennung", "gpu" if "--gpu" in sys.argv else "cpu"], cwd=HIER, stdout=log, stderr=subprocess.STDOUT); sp = None
    if "--ohne-spiel" not in sys.argv: os.startfile("steam://rungameid/868020")
    fertig = False
    sage("Hallo Uli, gleich geht der Test los. Setz bitte das Headset auf und halte beide Hände vor dich.")
    try:
        t0 = time.time(); seit = None
        while time.time() - t0 < 420 and d.poll() is None:                       # warten: getragen und mindestens eine Hand ununterbrochen 3 s im Bild
            ok = vs.getTrackedDeviceActivityLevel(0) == openvr.k_EDeviceActivityLevel_UserInteraction and any(valid()) and treiber_da(vs)
            seit = (seit or time.time()) if ok else None
            if ok and time.time() - seit > 3 and time.time() - t0 > 45: break
            warte(vs, 0.2)
        else: print("Niemand im Headset, Haende nicht in SteamVR oder Dienst beendet:", treiber_da(vs), d.poll()); return 1
        sp = subprocess.Popen([PY, "vr_spiegel.py", "400", "15", os.path.join(AUF, f"live_{stempel}_vr.mp4")], cwd=HIER, stdout=log, stderr=subprocess.STDOUT)
        with open(os.path.join(AUF, f"live_{stempel}.csv"), "w", newline="") as fh:
            w = csv.writer(fh); w.writerow(["schritt", "uhrzeit", "qpc_s"])
            sage("Die Aufnahme läuft, nur Kamera und VR-Bild. Wir fangen an.")
            for name, text, s in SCHRITTE:
                if name == "Controller" and None in dienst.finde_controller(vs):        # 2026-12-19: Schritt lief ohne verbundene Controller
                    sage("Schalte bitte beide Controller mit der PS-Taste ein. Ich warte kurz."); t1 = time.time()
                    while None in dienst.finde_controller(vs) and time.time() - t1 < 40: warte(vs, 0.5)
                    print("Controller verbunden:", dienst.finde_controller(vs), flush=True)
                sage(text); w.writerow([name, datetime.now().isoformat(), f"{time.perf_counter():.3f}"]); fh.flush(); print(name, datetime.now().time(), flush=True); warte(vs, s)
            w.writerow(["Ende", datetime.now().isoformat(), f"{time.perf_counter():.3f}"])
        fertig = True
    except RuntimeError as ex: print("Abbruch:", ex, flush=True)
    finally:
        if sp is not None:
            open(stop, "w").close()                                             # beendet Spiegel und Dienst sauber
            try: sp.wait(15)
            except subprocess.TimeoutExpired: sp.terminate()
        open(stop, "w").close()
        try: d.wait(40)
        except subprocess.TimeoutExpired: d.terminate()
        if os.path.exists(stop): os.remove(stop)
        openvr.shutdown(); log.close()
        sage("Fertig. Die Aufnahme ist aus. Danke, du kannst das Headset abnehmen." if fertig else "Der Test ist abgebrochen. Die Aufnahme ist aus.")
    print("live_" + stempel, "fertig", fertig); return 0
if __name__ == "__main__": sys.exit(main())

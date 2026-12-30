"""Handtracking-Dienst: PSVR2-Kamerastream -> MediaPipe -> 3D -> Skelett -> Shared Memory fuer den SteamVR-Treiber.
Aufruf: dienst.py [Sekunden (0 = bis Strg+C)] [--modus haende|controller] [--aussehen quest3|hell|dunkel|controller|unsichtbar] [--erkennung cpu|gpu|mediapipe]
Modus/Aussehen stehen in einstellungen.json (umschalten auch mit modus.py oder Geste: links Daumen an kleinen Finger 1,5 s).
Voraussetzung: SteamVR laeuft, Headset getragen."""
import argparse, os, pickle, ctypes, mmap, struct, subprocess, sys, time, numpy as np, cv2, openvr, mediapipe as mp
from concurrent.futures import ThreadPoolExecutor, wait
from types import SimpleNamespace
from mediapipe.tasks.python import vision, BaseOptions
import geom, steuerung, handposen, armband, spielhand
import tracker
from tracker import Tracker
from retarget import m2q, q2m

FEED_SIZE = 24 + 2 * (16 + 12 + 16 + 31 * 16 * 2)
VORRANG = 1 << 9           # hflags: Kamerahand soll die SteamVR-Handrolle bekommen (Controller liegt woanders)
FEED_VERSION = 3          # 3: Kopf-Flags (Modus, Aussehen) + je Hand Controller-Index/Versatz (+ Handform-Variante Bit 16-23)
FEED_NAME = "Local\\PSVR2HandTrackingFeed"
STILLSTAND_S = 1.0        # so lange ohne neues Kamerabild -> Videostrom neu anfordern
HIER = os.path.dirname(os.path.abspath(__file__))
AUFNAHMEN = os.path.join(HIER, "aufnahmen")   # Mitschnitte (je Lauf eigene Datei mit Zeitstempel, nie ueberschreiben)
geom.undistort.__defaults__ = (14,)

def blob(h, hflags=0, pose=None):
    """h = Tracker-/Controller-Ausgabe oder None; pose = (pos, quat) ueberschreibt die Pose (Controller-Versatz)."""
    if h is None and pose is None: return struct.pack("<IffI", 0, 0, 0, hflags) + bytes(12 + 16 + 31 * 32)
    pos, quat = pose if pose is not None else (h["pos"], h["quat"])
    if h is None: return struct.pack("<IffI", 0, 0, 0, hflags) + struct.pack("<3f", *pos) + struct.pack("<4f", *quat) + bytes(31 * 32)
    bp = b"".join(struct.pack("<4f", *p, 1.0) for p in h["bone_pos"]); bq = b"".join(struct.pack("<4f", *q) for q in h["bone_quat"])
    return struct.pack("<IffI", 1, h["pinch"], h["grip"], hflags) + struct.pack("<3f", *pos) + struct.pack("<4f", *quat) + bp + bq

def schreibe(mm, seq, teile, t, flags):
    """t = Aufnahmezeit des Kamerabilds in QPC-Sekunden; Posen im Treiberraum (Raw) bzw. Versatz im Controllerraum."""
    mm.seek(8); mm.write(struct.pack("<I", (seq * 2 - 1) & 0xFFFFFFFF))           # ungerade = Schreibvorgang
    mm.seek(12); mm.write(struct.pack("<I", flags)); mm.write(struct.pack("<d", t))
    mm.seek(24); mm.write(teile[0] + teile[1])
    mm.seek(0); mm.write(struct.pack("<II", 0x31544850, FEED_VERSION))
    mm.seek(8); mm.write(struct.pack("<I", (seq * 2) & 0xFFFFFFFF))

class Auge:
    """Ein Auge: eigener Detektor im Video-Modus (Tracking zwischen den Bildern) und eigenes CLAHE."""
    def __init__(self, E, h):
        o = vision.HandLandmarkerOptions(base_options=BaseOptions(model_asset_path=os.path.join(HIER, "modelle", "hand_landmarker.task")),
            running_mode=vision.RunningMode.VIDEO, num_hands=2, min_hand_detection_confidence=0.3,
            min_hand_presence_confidence=0.3, min_tracking_confidence=0.3)
        self.det = vision.HandLandmarker.create_from_options(o); self.clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))
        self.E, self.h = E, h

    def run(self, img, ts):
        eye = self.clahe.apply(np.ascontiguousarray(img))
        r = self.det.detect_for_video(mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(eye, cv2.COLOR_GRAY2RGB)), ts)
        return [(hd[0].category_name, np.array([[p.x * self.E, p.y * self.h] for p in lm])) for lm, hd in zip(r.hand_landmarks, r.handedness)]

# Live-Test Hand Lab (2026-12-14): "Haende beim Haengenlassen viel zu weit oben, als ob die Arme zu kurz waeren". Mitschnitt: die
# Kameras sehen die Hand bis ~50 cm unter dem Kopf, verloren wurde sie im Mittel bei -22 cm (Kopfraum) -> das Spiel hielt sie dort.
# Verschwindet eine Hand unten aus dem Bild, sinkt sie jetzt in 0,5 s zur Haengeposition neben dem Koerper (Drehung/Finger bleiben).
# Headset-Test 2026-12-20: schnell gesenkte Haende verschwinden schon hoeher (Bewegungsunschaerfe) -> auch ab -0,15 m, wenn sie abwaerts laufen.
SINK_FALL, SINK_TEMPO = -0.15, -0.4          # m, m/s
SINK_AB, SINK_ZIEL, SINK_S, SINK_MAX = -0.28, (0.20, -0.68, -0.08), 0.5, 5.0
# Headset-Test fp7 (2026-12-24): "nach oben ... bleiben die Haende einfach da stehen" -> oben wie unten: steigend verlorene Hand
# (fp7: 64 Verluste ueber -0,10 m, Median -0,04 m, 0,45 m/s aufwaerts) gleitet in 0,5 s weiter zur hochgestreckten Lage.
STEIG_AB, STEIG_TEMPO, STEIG_ZIEL = -0.05, 0.3, (0.22, 0.40, -0.30)   # m, m/s, m (Kopfraum)
def absinken(out, frisch, Rk, tk, tc, sink, arm=0.60):
    out = list(out)
    for s in (0, 1):
        if frisch[s] and out[s] is not None:
            h = (np.asarray(out[s]["pos"]) - tk) @ Rk; vor = sink[s]; vy = 0.0
            if vor is not None and 0 < tc - vor[0] < 0.2: vy = vor[3] + 0.3 * ((h[1] - vor[1][1]) / (tc - vor[0]) - vor[3])   # Tempo nach unten, geglaettet
            sink[s] = (tc, h, out[s], vy); continue
        if sink[s] is None: continue
        t0, h0, o0, vy = sink[s]
        if tc - t0 > SINK_MAX: continue
        if h0[1] <= SINK_AB or (h0[1] <= SINK_FALL and vy <= SINK_TEMPO): z = SINK_ZIEL
        elif h0[1] >= STEIG_AB and vy >= STEIG_TEMPO: z = STEIG_ZIEL
        else: continue
        ziel = np.array([z[0] * (1 if s == 1 else -1), z[1], z[2]])
        u = min(1.0, (tc - t0) / SINK_S); u = u * u * (3 - 2 * u)
        o = dict(o0); o["pos"] = (h0 + u * (ziel - h0)) @ Rk.T + tk; out[s] = o
    for s in (0, 1):   # virtueller Arm (Besitzer 2026-12-24): auch Vorhersage/Gleiten nie weiter als Armlaenge von der Schulter
        if out[s] is None: continue
        sh = np.array([tracker.SCHULTER[0] * (1 if s == 1 else -1), tracker.SCHULTER[1], tracker.SCHULTER[2]])
        d = (np.asarray(out[s]["pos"]) - tk) @ Rk - sh; n = float(np.linalg.norm(d)); r = tracker.ARM_TOL * arm
        if n > r: o = dict(out[s]); o["pos"] = (sh + d * (r / n)) @ Rk.T + tk; out[s] = o
    return out

# Armband-Marker (2026-12-14, Vorschlag des Besitzers): solange MediaPipe die Hand frisch sieht, lernt MarkerKalib den festen Versatz
# Marker -> Handgelenk-Pose; faellt die Hand aus (Handflaeche zu sich, gedrehte Faust, schnelle Bewegung), traegt der Marker Lage
# und Drehung weiter (Finger/Form bleiben auf dem letzten Stand). Ohne Marker im Bild aendert sich nichts.
def armband_lage(out, frisch, mk_px, Rk, tk, mkal, mletzt, mstat):
    posen = armband.marker_posen(mk_px[0], mk_px[1]) if mk_px[0] and mk_px[1] else {}
    if not posen: return out, frisch
    mstat["gesehen"] += 1
    welt = {i: (Rk @ m + tk, Rk @ R, g) for i, (m, R, g) in posen.items()}
    out, frisch = list(out), list(frisch)
    for s in (0, 1):
        if frisch[s] and out[s] is not None:
            mletzt[s] = out[s]
            for i, (m, R, _) in welt.items():
                if armband.SEITE[i] == s: mkal.lerne(i, m, R, np.asarray(out[s]["pos"], float), q2m(out[s]["quat"])); mstat["gelernt"] += 1
        elif mletzt[s] is not None:
            h = mkal.hand(welt, s)
            if h is not None:
                o = dict(mletzt[s]); o["pos"] = h[0]; o["quat"] = np.asarray(m2q(h[1]), float); out[s] = o; frisch[s] = True; mstat["getragen"] += 1
    return out, frisch

def m34(m): return np.array([[m[r][c] for c in range(4)] for r in range(3)])

KOPF_Z = {"verlauf": 0, "bild": 0, "aktuell": 0, "keine": 0}   # Herkunft der Kopfpose (Diagnose, im Statusausdruck)

KOPF_V = []      # Verlauf (Zeit, Quaternion, Position) der Raw-Kopfpose

def kopf_merken(vs):
    """Aktuelle Kopfpose mit Zeitstempel in den Verlauf (0,6 s). Aus der Dienstschleife so oft wie moeglich aufrufen."""
    cur = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]; t = time.perf_counter()
    if not cur.bPoseIsValid: return
    M = m34(cur.mDeviceToAbsoluteTracking.m)
    if not np.isfinite(M).all(): return
    q = m2q(M[:, :3])
    if KOPF_V and q @ KOPF_V[-1][1] < 0: q = -q
    KOPF_V.append((t, q, M[:, 3].copy()))
    while KOPF_V and t - KOPF_V[0][0] > 0.6: KOPF_V.pop(0)

def kopf_bei(tc, luecke=0.1):
    """Kopfpose zum Zeitpunkt tc aus dem Verlauf (interpoliert) oder None. Nachtest 2026-12-19: 98 % der Bilder bekamen die Pose NACH der
    Erkennung (~65 ms zu spaet) -> die Haende wanderten bei jeder Kopfdrehung mit und sprangen zurueck."""
    for a, b in zip(reversed(KOPF_V[:-1]), reversed(KOPF_V)):
        if a[0] <= tc <= b[0]:
            if b[0] - a[0] > luecke: return None
            f = (tc - a[0]) / max(b[0] - a[0], 1e-9); q = a[1] + f * (b[1] - a[1])
            return q2m(q / np.linalg.norm(q)), a[2] + f * (b[2] - a[2])
    return None

def kopfpose(vs, hdr, tc=None):
    """Kopf->Treiberraum (R, t) zum Aufnahmezeitpunkt: Pose aus dem Kamerabild-Kopf (Standing) nach Raw umgerechnet; sonst aktuelle Raw-Pose.
    Die Bildpose gilt nur, wenn sie zur aktuellen passt (< 0,3 m und < 30 Grad): ein falsch angenommenes Universum faellt so heraus. Vorrang hat der eigene Verlauf (tc): genau zum Aufnahmezeitpunkt und immer aus derselben Quelle."""
    if tc is not None and (v := kopf_bei(tc)) is not None: KOPF_Z["verlauf"] += 1; return v
    cur = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]
    c = m34(cur.mDeviceToAbsoluteTracking.m) if cur.bPoseIsValid else None
    if c is not None and not np.isfinite(c).all(): c = None
    p = hdr.trackedDevicePose
    if p.bPoseIsValid:
        Z = np.vstack([m34(vs.getRawZeroPoseToStandingAbsoluteTrackingPose().m), [0, 0, 0, 1]])
        raw = (np.linalg.inv(Z) @ np.vstack([m34(p.mDeviceToAbsoluteTracking.m), [0, 0, 0, 1]]))[:3]
        if np.isfinite(raw).all() and c is not None and np.linalg.norm(raw[:, 3] - c[:, 3]) < 0.3 and \
                np.trace(raw[:, :3].T @ c[:, :3]) > 1 + 2 * np.cos(np.radians(30)):
            KOPF_Z["bild"] += 1; return raw[:, :3], raw[:, 3]
    if c is not None: KOPF_Z["aktuell"] += 1; return c[:, :3], c[:, 3]
    KOPF_Z["keine"] += 1; return None

def finde_controller(vs):
    """Echte Controller (nicht unsere virtuellen Haende) -> [Index links, Index rechts] oder None."""
    res = [None, None]
    for i in range(1, openvr.k_unMaxTrackedDeviceCount):
        try:
            if vs.getTrackedDeviceClass(i) != openvr.TrackedDeviceClass_Controller: continue
            if vs.getStringTrackedDeviceProperty(i, openvr.Prop_TrackingSystemName_String) == "psvr2hands": continue
            rolle = vs.getControllerRoleForTrackedDeviceIndex(i)
            if rolle not in (openvr.TrackedControllerRole_LeftHand, openvr.TrackedControllerRole_RightHand):
                rolle = vs.getInt32TrackedDeviceProperty(i, openvr.Prop_ControllerRoleHint_Int32)
        except Exception: continue
        if rolle == openvr.TrackedControllerRole_LeftHand and res[0] is None: res[0] = i
        elif rolle == openvr.TrackedControllerRole_RightHand and res[1] is None: res[1] = i
    return res

def beruehrt(vs, i):
    """Controller-Taste/Touchflaeche beruehrt oder gedrueckt (Legacy-Zustand). Ohne Daten -> False (dann gilt nur die Bewegung)."""
    if i is None: return False
    try: ok, z = vs.getControllerState(i); return bool(ok and (z.ulButtonTouched | z.ulButtonPressed))
    except Exception: return False

def controller_posen(vs, idx, alter):
    """Raw-Posen der Controller zum Aufnahmezeitpunkt: aktuelle Pose, mit der gemessenen Geschwindigkeit um das Bildalter
    zurueckgerechnet (keine Annahme ueber negative Vorhersage in OpenVR). -> je Seite (R, p, ruhig) oder None."""
    try: posen = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, openvr.k_unMaxTrackedDeviceCount)
    except Exception: return [None, None]
    a = float(np.clip(alter, 0, 0.2)); out = []
    for i in idx:
        if i is None or not posen[i].bPoseIsValid: out.append(None); continue
        M = m34(posen[i].mDeviceToAbsoluteTracking.m); v = np.array(posen[i].vVelocity.v[:]); w = np.array(posen[i].vAngularVelocity.v[:])
        if not (np.isfinite(M).all() and np.isfinite(v).all() and np.isfinite(w).all()): out.append(None); continue
        th = float(np.linalg.norm(w)) * a; R = M[:, :3]
        if th > 1e-9:                                                       # Drehung um -w*a (Rodrigues), Weltachsen
            k = -w / np.linalg.norm(w); K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
            R = (np.eye(3) + np.sin(th) * K + (1 - np.cos(th)) * K @ K) @ R
        ruhig = bool(np.linalg.norm(v) < 0.15 and np.linalg.norm(w) < 0.5)  # nur in Ruhe kalibrieren (Filterverzug der Kamerapose)
        out.append((R, M[:, 3] - v * a, ruhig))
    return out

def qpc_frequenz():
    f = ctypes.c_int64()
    return float(f.value) if ctypes.windll.kernel32.QueryPerformanceFrequency(ctypes.byref(f)) and f.value > 0 else 1e7

def vorrang():
    """Dienst neben einem Spiel nicht ausbremsen: Prioritaet 'hoeher als normal' und Windows-Stromsparmodus fuer Hintergrundprozesse
    (EcoQoS) aus. 2026-12-19: Erkennung neben Beat Saber 42-45 statt 16-20 ms je Bildpaar. -> (Prioritaet ok, Drosselung aus)"""
    class Drossel(ctypes.Structure): _fields_ = [("Version", ctypes.c_uint32), ("ControlMask", ctypes.c_uint32), ("StateMask", ctypes.c_uint32)]
    try:
        k = ctypes.WinDLL("kernel32"); k.GetCurrentProcess.restype = ctypes.c_void_p
        k.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint32]; k.SetProcessInformation.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_uint32]
        p = k.GetCurrentProcess(); d = Drossel(1, 1, 0)
        return bool(k.SetPriorityClass(p, 0x8000)), bool(k.SetProcessInformation(p, 4, ctypes.byref(d), ctypes.sizeof(d)))
    except (OSError, AttributeError): return False, False

def ansage(text):
    """Sprachansage im Hintergrund (blockiert den Dienst nicht)."""
    # direkt aufs Headset (ansage.py): Windows-Standard kann ein anderes Gerät sein, dort hoert man im Headset nichts
    try: subprocess.Popen([sys.executable, os.path.join(HIER, "ansage.py"), text], creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except OSError: pass

def sichere(mitschnitt, ziel):
    """Mitschnitt atomar schreiben (erst .tmp, dann ersetzen): eine halb geschriebene Datei gibt es nie."""
    try:
        os.makedirs(os.path.dirname(ziel), exist_ok=True)
        with open(ziel + ".tmp", "wb") as fh: pickle.dump(list(mitschnitt), fh)
        os.replace(ziel + ".tmp", ziel); return True
    except OSError as ex: print("Mitschnitt nicht gespeichert:", ex, flush=True); return False

def flags_von(e): return (1 if e["modus"] == "controller" else 0) | (steuerung.AUSSEHEN.index(e["aussehen"]) << 8)

class AugeSicher:
    """ONNX-Erkennung (Prozessor oder Grafikkarte) mit Rueckfall: faellt sie aus, uebernimmt MediaPipe."""
    def __init__(self, E, h, anbieter): import auge_gpu; self.E, self.h = E, h; self.a = auge_gpu.AugeGPU(E, h, anbieter); self.onnx = True; self.hinweis = []
    def run(self, img, ts):
        try: self.a.hinweis = self.hinweis; return self.a.run(img, ts)
        except Exception as ex:
            if not self.onnx: raise
            print(f"ONNX-Erkennung ausgefallen ({type(ex).__name__}: {ex}) -> MediaPipe", flush=True); self.onnx = False; self.a = Auge(self.E, self.h); return self.a.run(img, ts)

def baue_augen(art, E, h, n=2):
    for was, anbieter in {"gpu": (("Grafikkarte", "DmlExecutionProvider"), ("Prozessor", "CPUExecutionProvider")), "cpu": (("Prozessor", "CPUExecutionProvider"),)}.get(art, ()):
        try:
            import auge_gpu
            augen = [AugeSicher(E, h, anbieter) for _ in range(n)]
            print("Erkennung:", was, "" if was == "Prozessor" else f"niedrige GPU-Prioritaet: {auge_gpu.gpu_vorrang_niedrig()}", flush=True); return augen
        except Exception as ex: print(f"Erkennung {was} nicht verfuegbar ({type(ex).__name__}: {ex}) -> naechste", flush=True)
    print("Erkennung: MediaPipe", flush=True)
    return [Auge(E, h) for _ in range(n)]

def argumente(argv):
    p = argparse.ArgumentParser(description="PSVR2 Handtracking-Dienst")
    p.add_argument("dauer", nargs="?", type=float, default=0.0, help="Sekunden (0 = bis Strg+C)")
    p.add_argument("--modus", choices=steuerung.MODI); p.add_argument("--aussehen", choices=steuerung.AUSSEHEN)
    p.add_argument("--aufzeichnen", action="store_true", help="Testaufzeichnung: Kamerabild mit Handpunkten + VR-Spiegel nach aufnahmen/")
    p.add_argument("--roh-alle", type=float, default=0, metavar="SEK", help="mit --roh: die ersten SEK Sekunden getragen jedes Bild statt jedes 10. (Netzvergleich bei voller Rate)")
    p.add_argument("--roh", action="store_true", help="jedes 10. Kamerabild unbearbeitet als PNG (Trainingsdaten, Kontrastvergleich), nur bei getragenem Headset; auch ohne --aufzeichnen (dann kein VR-Spiegel)")
    p.add_argument("--erkennung", choices=("cpu", "gpu", "mediapipe"), default="cpu", help="cpu = ONNX-Modelle auf dem Prozessor (auge_gpu.py), gpu = dieselben auf der Grafikkarte; beide fallen bei Fehlern auf mediapipe zurueck. Vorsicht gpu: 2026-12-20 Bluescreen in nvlddmkm.sys (0x3B) waehrend GPU-Erkennung neben SteamVR")
    p.add_argument("--kein-spiel", action="store_true", help="Testlauf: nicht starten, wenn ein VR-Spiel laeuft")
    # Standard seit 2026-12-23 (Nutzer: "immer mit 4 Kameras ... die Durchsicht ist ja auch egal"); --bc4 erzwingt den alten Weg
    p.add_argument("--kamera4", action="store_true", default=True, help="Standard: alle vier Headset-Kameras (kamera4.py, Lage aus kamera4_T.json); ohne Vier-Kamera-Treiber automatisch SteamVR-Kamerastrom. SteamVR-Durchsicht ist so lange aus")
    p.add_argument("--bc4", dest="kamera4", action="store_false", help="nur den SteamVR-Kamerastrom (zwei Kameras) nutzen, Durchsicht bleibt an")
    p.add_argument("--kinect", action="store_true", help="Kinect V1 als Aufpasser: grob falsche, von keiner Headset-Kamera bestaetigte Hand auf das Kinect-Handgelenk ziehen (kinect/pruefung.py); nicht zusammen mit kinect_logger.py")
    p.add_argument("--feed", default=FEED_NAME, help="Name des Shared Memory (Tests: eigener Name, nie der Live-Feed)")
    a = p.parse_args(argv)
    if not (0 <= a.dauer < 1e7): p.error("dauer ausserhalb 0..1e7")
    if not (a.feed.startswith("Local\\") and 6 < len(a.feed) < 128 and a.feed[6:].replace("_", "").replace("-", "").isalnum()): p.error("feed: Local\\<Name> erwartet")
    return a

def spiel_laeuft():
    """Prozessnummer des laufenden VR-Spiels (0 = keins). 2026-12-19: Tests liefen versehentlich neben Beat Saber."""
    try: return int(openvr.VRApplications().getCurrentSceneProcessId())
    except Exception: return 0

def spiel_schluessel():
    """Anwendungsschluessel des laufenden VR-Spiels (z. B. steam.app.868020), '' = keins/unbekannt."""
    try: return openvr.VRApplications().getApplicationKeyByProcessId(spiel_laeuft())
    except Exception: return ""

def main(argv=None):
    a = argumente(sys.argv[1:] if argv is None else argv)
    if a.modus or a.aussehen:
        e = steuerung.lade(); e.update({k: v for k, v in (("modus", a.modus), ("aussehen", a.aussehen)) if v}); steuerung.speichere(e)
    beob = steuerung.Beobachter(); einst = beob.aktuell(); print("Modus:", einst["modus"], "Finger:", einst["finger"], "Aussehen:", einst["aussehen"], "Vorrang:", vorrang(), flush=True)
    try: vs = openvr.init(openvr.VRApplication_Background)
    except openvr.OpenVRError as ex: print(f"SteamVR nicht erreichbar ({ex}) - Dienst nicht gestartet. SteamVR mit Headset starten, dann erneut.", flush=True); return 2
    cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
    if a.kein_spiel and (pid := spiel_laeuft()): print(f"VR-Spiel laeuft (Prozess {pid}) - Dienst nicht gestartet", flush=True); openvr.shutdown(); return 3
    k4 = None
    if a.kamera4:
        try:
            import kamera4; k4 = kamera4.Kamera4(); geom.lochkamera(); print("Kameras: untere Headset-Kameras 640er (kamera4_T.json)", flush=True)
        except Exception as ex:
            if k4 is not None: k4.close()
            k4 = None; print(f"Vier-Kamera-Bilder nicht verfuegbar ({type(ex).__name__}: {ex}) -> SteamVR-Kamerastrom", flush=True)
    w, h, size = cam.getCameraFrameSize(hmd, 0); E = w // 2
    if k4: w, h, E = 2 * kamera4.SEITE, kamera4.SEITE, kamera4.SEITE
    augen = baue_augen(a.erkennung, E, h, 4 if k4 else 2); pool = ThreadPoolExecutor(4)
    if not k4:
        arr = (openvr.HmdMatrix34_t * 2)()
        vs.getArrayTrackedDeviceProperty(hmd, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
        geom.T = [np.array([[arr[i].m[r][c] for c in range(4)] for r in range(3)]) for i in range(2)]
        import controller_abgleich
        geom.T, korr = controller_abgleich.anwenden(geom.T)
        if korr: print(f"Kamerakorrektur aus {korr.get('quelle')} aktiv (kamera_korrektur.json; Datei loeschen = aus)", flush=True)
    tr = Tracker(); kal = [steuerung.ControllerKalib(), steuerung.ControllerKalib()]; geste = steuerung.Gesten(); griff = [steuerung.Griff(0), steuerung.Griff(1)]; gehalten = [steuerung.Gehalten(), steuerung.Gehalten()]
    vorrang_s = [steuerung.Vorrang(), steuerung.Vorrang()]; vr_alt = [False, False]
    form = [handposen.Formwahl("left"), handposen.Formwahl("right")]
    import fingersicher; sicher = [fingersicher.FingerSicher("left"), fingersicher.FingerSicher("right")]
    mkal = armband.MarkerKalib(); mletzt = [None, None]; mstat = {"gesehen": 0, "gelernt": 0, "getragen": 0}   # Armband-Marker
    sink = [None, None]                                                   # letzte frische Hand je Seite (Kopfraum) fuer absinken()   # Handform-Variante des Rendermodells je Seite
    spiel, anpassung = None, None                              # Anpassung an das laufende Spiel (spielhand.py)
    pr = kq = None
    if a.kinect:
        try:
            sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "kinect")); import pruefung
            import collections; kstat = collections.Counter(); pr, kq = pruefung.Pruefung(), pruefung.KinectQuelle(); print("Kinect-Aufpasser an", flush=True)
        except Exception as ex: pr = kq = None; print("Kinect-Aufpasser aus:", type(ex).__name__, ex, flush=True)
    ctrl_idx, t_suche = [None, None], -1e9; qpf = qpc_frequenz(); tc_vorher = 0.0; fehler = 0
    mm = mmap.mmap(-1, FEED_SIZE, tagname=a.feed)
    handle = None if k4 else cam.acquireVideoStreamingService(hmd); puffer = None if k4 else [(ctypes.c_ubyte * size)(), (ctypes.c_ubyte * size)()]; last = -1
    # Vorlauf (2026-12-19, "Erkennung ist zu langsam"): waehrend Bild k verrechnet wird, laeuft die Erkennung von Bild k+1 schon.
    # OpenVR wird weiter nur aus diesem Thread aufgerufen; zwei Puffer, damit Bild k beim Holen von k+1 unveraendert bleibt.
    vorlauf = None; nr = 0; t_marker = -1e9
    def hole():
        """Neuestes Kamerabild holen und Erkennung starten -> (hdr, Bild, Hand-Futures, Marker-Futures) oder None (kein neues Bild)."""
        nonlocal nr
        if k4:                                               # Vier-Kamera-Bilder: Kopf wie BC4 (Zeit in QPC-Takten), Kopfpose aus dem eigenen Verlauf
            b = k4.neuestes()
            if b is None: return None
            nr += 1; g = np.hstack([b.bilder[0], b.bilder[1]]); ts = nr * 17
            hdr = SimpleNamespace(nFrameSequence=b.nummer, ulFrameExposureTime=int(b.zeit * qpf), trackedDevicePose=SimpleNamespace(bPoseIsValid=False), oben=(b.bilder[2], b.bilder[3]))
            mk = [pool.submit(armband.erkenne, g[:, e * E:(e + 1) * E]) for e in (0, 1)] if nr % 10 == 0 or time.perf_counter() - t_marker < 1.0 else None
            return hdr, g, [pool.submit(augen[e].run, g[:, e * E:(e + 1) * E], ts) for e in (0, 1)] + [pool.submit(augen[e].run, b.bilder[e], ts) for e in (2, 3)], mk
        # erst nur die Kopfdaten (0,02 ms): mit Puffer kopiert OpenVR jedes Mal 8 MB (~6 ms), auch wenn kein neues Bild da ist
        if cam.getVideoStreamFrameBuffer(handle, 0, None, 0).nFrameSequence == last: return None
        b = puffer[nr % 2]; hdr = cam.getVideoStreamFrameBuffer(handle, 0, b, size)
        if hdr.nFrameSequence == last: return None
        nr += 1; g = np.frombuffer(b, np.uint8).reshape(h, w, 4)[:, :, 0]; ts = nr * 17
        # ohne Armband im Bild nur jedes 10. Bild danach suchen (kostet ~4 ms je Bild)
        mk = [pool.submit(armband.erkenne, g[:, e * E:(e + 1) * E]) for e in (0, 1)] if nr % 10 == 0 or time.perf_counter() - t_marker < 1.0 else None
        return hdr, g, [pool.submit(augen[e].run, g[:, e * E:(e + 1) * E], ts) for e in (0, 1)], mk
    seq = 0; n = 0; t0 = time.perf_counter(); alter = []; mitschnitt = []
    auf = None; t_sich = time.perf_counter()
    ziel = os.path.join(AUFNAHMEN, time.strftime("mitschnitt_%Y-%m-%d_%H%M%S.pkl"))   # ein Lauf = eine Datei, laufend gesichert
    stopdatei = os.path.join(AUFNAHMEN, "STOP")                                    # sauberes Beenden von aussen: Datei anlegen
    if os.path.exists(stopdatei): os.remove(stopdatei)                             # alte STOP-Datei (Dienst war schon weg) beendete sonst den neuen Lauf nach 5 s
    if a.aufzeichnen:
        import aufzeichnung
        auf = aufzeichnung.Aufzeichnung(AUFNAHMEN, time.strftime("%Y-%m-%d_%H%M%S"), oeffne_spiegel=lambda: openvr.VRCompositor().showMirrorWindow())
    roh = os.path.join(AUFNAHMEN, time.strftime("roh_%Y-%m-%d_%H%M%S")) if a.roh else None
    if roh: os.makedirs(roh, exist_ok=True)
    roh_bis = None                                                                  # Ende der Vollrate (ab erstem getragenen Bild)
    t_bild = t_status = time.perf_counter(); n_status = 0; neustarts = 0; strom_fehler = 0; tc = t0
    getragen = False; t_tragen = t_hand = -1e9                                     # nur dann Kamerabild aufzeichnen
    warte = STILLSTAND_S; abgesetzt = False; t_standby_anf = 0.0
    try:
        while not a.dauer or time.perf_counter() - t0 < a.dauer:
            jetzt = time.perf_counter(); kopf_merken(vs)
            if jetzt - t_status >= 5.0:                              # Status zeitbasiert: auch ein stehender Videostrom ist sichtbar
                del alter[:-60]
                print(f"{(n - n_status) / (jetzt - t_status):.0f} Bilder/s, Alter {np.mean(alter) * 1000 if alter else float('nan'):.0f} ms, Modus {einst['modus']}, "
                      f"Haende L={tr.ausgabe[0] is not None} R={tr.ausgabe[1] is not None}, Kalib {kal[0].n}/{kal[1].n}, Kopf {KOPF_Z}, "
                      f"Strom-Neustarts {neustarts}, Strom-Fehler {strom_fehler}, Fehler {fehler}, Armband {mstat} kalibriert {sorted(mkal.fertig)}", flush=True)
                t_status, n_status = jetzt, n
                if os.path.exists(stopdatei):
                    print("STOP-Datei gefunden -> sauber beenden", flush=True)
                    try: os.remove(stopdatei)
                    except OSError: pass
                    break
                if jetzt - t_sich >= 60.0: t_sich = jetzt; sichere(mitschnitt, ziel)   # harter Abbruch verliert hoechstens 1 min
            if jetzt - t_bild > warte:                               # Videostrom steht (Ursache 2026-12-12: Headset abgesetzt -> Kamera aus)
                t_bild = jetzt; last = -1
                if not abgesetzt: seq += 1; schreibe(mm, seq, [blob(None), blob(None)], jetzt, flags_von(einst))   # Treiber: Haende weg statt eingefroren
                try: stufe = vs.getTrackedDeviceActivityLevel(hmd)
                except Exception: stufe = -1
                if stufe == openvr.k_EDeviceActivityLevel_Standby:  # Naeherungssensor aus: nicht dauernd neu anfordern, nur warten
                    if not abgesetzt: print("Headset abgesetzt (Standby) -> warte, bis es wieder getragen wird", flush=True)
                    if not abgesetzt: t_standby_anf = jetzt            # erste Neuanforderung erst nach 4 s Standby
                    abgesetzt = True; warte = 0.25; time.sleep(0.25)
                    # Live-Test 2026-12-13: Headset meldete weiter Standby, obwohl es wieder getragen wurde -> Kamera blieb aus.
                    # Darum auch im Standby alle 4 s neu anfordern (kostet nichts, wenn wirklich abgesetzt).
                    if jetzt - t_standby_anf < 4.0: continue
                    t_standby_anf = jetzt; print("Standby, Kamera trotzdem neu anfordern", flush=True)
                elif abgesetzt: print("Headset wieder auf -> Videostrom neu anfordern", flush=True); abgesetzt = False; warte = STILLSTAND_S
                if k4: continue                                      # Vier-Kamera-Treiber kommt von selbst wieder (Anforderung laeuft weiter)
                neustarts += 1
                print(f"Videostrom steht seit {warte:.1f} s -> neu anfordern ({neustarts}. Mal)", flush=True)
                warte = min(warte * 2, 8.0)                          # Rueckzug: 1, 2, 4, 8 s, damit der Kameratreiber nicht dauernd Pause/Resume bekommt
                try: cam.releaseVideoStreamingService(handle)
                except Exception as ex: print("  Freigabe:", type(ex).__name__, ex, flush=True)
                time.sleep(0.2)
                try: handle = cam.acquireVideoStreamingService(hmd)
                except Exception as ex: print("  Anfordern:", type(ex).__name__, ex, flush=True); time.sleep(1.0)
                continue
            try:
                neu_bild, vorlauf = (vorlauf if vorlauf is not None else hole()), None
            except Exception as ex:
                strom_fehler += 1
                if strom_fehler <= 3 or strom_fehler % 500 == 0: print(f"Videostrom-Fehler ({strom_fehler}x): {type(ex).__name__}: {ex}", flush=True)
                time.sleep(0.005); continue
            if neu_bild is None: time.sleep(0.001); continue
            hdr, g, hand_f, mk_f = neu_bild
            last = hdr.nFrameSequence; n += 1; t_bild = time.perf_counter(); warte = STILLSTAND_S; abgesetzt = False
            tc = hdr.ulFrameExposureTime / qpf                      # Aufnahmezeit (QPC-Sekunden)
            if not 0.0 <= time.perf_counter() - tc < 0.5: tc = time.perf_counter() - 0.03   # unplausibel -> typische Latenz annehmen
            tc = max(tc, tc_vorher + 1e-4); tc_vorher = tc           # Zeit laeuft fuer die Filter nie rueckwaerts
            try:
                wait(hand_f + (mk_f or []))                             # beide Augen fertig, bevor das naechste Bild sie benutzt (auch bei Fehler)
                try: vorlauf = hole()
                except Exception: vorlauf = None                        # Stromfehler behandelt der naechste Durchlauf
                found = [f.result() for f in hand_f]
                mk_px = [f.result() for f in mk_f] if mk_f else [{}, {}]
                if any(mk_px): t_marker = time.perf_counter()
                if any(found): t_hand = tc
                if tc - t_tragen > 1.0:                                 # Datenschutz: abgesetztes Headset filmt den Raum nicht (2026-12-14: 40 min)
                    t_tragen = tc
                    try: getragen = vs.getTrackedDeviceActivityLevel(hmd) == openvr.k_EDeviceActivityLevel_UserInteraction
                    except Exception: getragen = False
                if auf is not None and (getragen or tc - t_hand < 10.0):
                    try: auf.kamera(g, E, found, tc - t0, f"t={tc - t0:7.2f}s  L={tr.ausgabe[0] is not None} R={tr.ausgabe[1] is not None}  Modus {einst['modus']}")
                    except Exception as ex: print("Aufzeichnung aus:", type(ex).__name__, ex, flush=True); auf.zu(); auf = None
                if roh and getragen and roh_bis is None: roh_bis = tc + a.roh_alle
                roh_jetzt = roh and getragen and (n % 10 == 0 or tc < roh_bis)
                if roh_jetzt: pool.submit(cv2.imwrite, os.path.join(roh, f"{tc:.3f}.png"), g.copy())
                # fp6: obere Kameras sahen die Hand an gleicher Stelle 6 % statt 51 % (fp5) -> deren Bilder mit ablegen, um den Leser zu pruefen
                if roh_jetzt and getattr(hdr, "oben", None): pool.submit(cv2.imwrite, os.path.join(roh, f"oben_{tc:.3f}.png"), np.hstack(hdr.oben))
                kopf_merken(vs); kp = kopfpose(vs, hdr, tc)
                Rk, tk = kp if kp is not None else (None, None)
                out = tr.update(found if kp is not None else [[], []], tc, Rk, tk)   # ohne Kopfpose keine Messung (nur Halten)
                for e in (0, 1): augen[e].hinweis = tr.vorhersage(e, Rk, tk, tc) if kp is not None else []
                frisch = [out[s] is not None and tr.gueltig[s] >= tc - 1e-9 for s in (0, 1)]   # neue Messung (nicht nur gehalten)
                # gehaltene Pose (Hand kurz verloren) laenger als 0,15 s: Tasten loslassen, Geste nicht weiterzaehlen
                out = [o if o is None or frisch[s] or tc - tr.gueltig[s] < 0.15 else dict(o, pinch=0.0, grip=0.0) for s, o in enumerate(out)]
                einst = beob.aktuell()
                tr.armlaenge = einst["armlaenge"]
                tr.kreuzen = einst["kreuzen"]
                tr.grenzen = einst["grenzen"]
                for f in sicher: f.kuppen_an = einst["grenzen"]
                if einst["geste"] and geste.update(out[0] if frisch[0] else None, tc):   # Umschaltgeste
                    einst = dict(einst, modus="controller" if einst["modus"] == "haende" else "haende")
                    try: steuerung.speichere(einst)
                    except OSError as ex: print("Einstellungen nicht gespeichert:", ex, flush=True)
                    beob.setze(einst)                                   # sofort gueltig, auch wenn Speichern scheiterte
                    ansage("Controller-Modus" if einst["modus"] == "controller" else "Hand-Modus"); print("Geste: Modus ->", einst["modus"], flush=True)
                # Controller-Kopplung: im Controller-Modus immer, im Hand-Modus automatisch, sobald ein echter Controller (am Handgelenk
                # oder in der Hand) zur Kamerahand passt (Schlusstest: Modus haende -> Controller wurden nie benutzt).
                if time.perf_counter() - t_suche > 2.0:
                    neu = finde_controller(vs); t_suche = time.perf_counter()
                    for s in (0, 1):
                        if neu[s] != ctrl_idx[s]:
                            kal[s] = steuerung.ControllerKalib(); print(f"Controller {'links' if s == 0 else 'rechts'}: Geraet {neu[s]}", flush=True)
                    ctrl_idx = neu
                    if (k := (spiel_laeuft(), spiel_schluessel())) != spiel:
                        spiel, anpassung = k, spielhand.fuer(k[1]); print(f"Spiel: {k[1] or 'keins'}, Handanpassung {'an' if anpassung else 'aus'}", flush=True)
                cp = controller_posen(vs, ctrl_idx, time.perf_counter() - tc)
                frisch_k = list(frisch)                              # von der Kamera gesehen (ohne Armband)
                if kp is not None: out, frisch = armband_lage(out, frisch, mk_px, Rk, tk, mkal, mletzt, mstat)
                if kp is not None: out = absinken(out, frisch, Rk, tk, tc, sink, getattr(tr, "armlaenge", 0.60))
                if kq is not None and kp is not None:
                    kg = kq.neueste(tc); out_vor = [o is None for o in out]; out = pr.update(tc, out, frisch_k, found, Rk, tk, kg)
                    for s in (0, 1):                          # Kinect-Lage, solange die Kamera die Hand nicht liefert (Diagnose Ueberkopf, v9)
                        if out_vor[s]:
                            w = (kg or {}).get(("handgelenk_l", "handgelenk_r")[s]); kstat["LR"[s] + ("-keine Person" if kg is None else "-kein Gelenk" if w is None else f"-Status{w[3]}") + ("-ersetzt" if out[s] is not None else "")] += 1
                if kq is not None and pr.lage is not None and not getattr(pr, "_gemeldet", False): pr._gemeldet = True; print("Kinect eingemessen", flush=True)
                if anpassung is not None: out = [o if o is None else anpassung(s, o, tc) for s, o in enumerate(out)]
                if einst["finger"] == "sicher": out = [sicher[s].update(o, frisch[s], tc) for s, o in enumerate(out)]   # Standard: Finger als Schalter
                teile = []; gekoppelt = False
                for s in (0, 1):
                    var = (out[s]["var"] if out[s] is not None and "var" in out[s] else form[s].update(out[s]["lm"] if frisch[s] else None, out[s].get("p2d") if frisch[s] else None)) << 16    # Treiber zeigt das passend gebeugte Handmodell
                    if cp[s] is not None and kal[s].ruhe_pruefen(cp[s][1], tc): print(f"Kopplung {s} geloest (Controller liegt still, Hand nicht daran)", flush=True)
                    if cp[s] is not None and frisch[s]:
                        if kal[s].bereit and kal[s].abweichung(cp[s][0], cp[s][1], out[s], tc): print(f"Kopplung {s} geloest (Controller weg von der Hand)", flush=True)
                        war = kal[s].bereit
                        if cp[s][2]: kal[s].lerne(cp[s][0], cp[s][1], out[s], now=tc, auto=einst["modus"] == "haende")
                        if kal[s].bereit and not war: print(f"Kopplung {s} aktiv (Versatz {np.linalg.norm(kal[s].pm) * 100:.1f} cm)", flush=True)
                    vr = VORRANG if vorrang_s[s].update(None if cp[s] is None else cp[s][1], out[s]["pos"] if frisch_k[s] and out[s] is not None else None, tc) else 0
                    if bool(vr) != vr_alt[s]: vr_alt[s] = bool(vr); print(f"Handrolle {'links' if s == 0 else 'rechts'}: {'Kamerahand (Controller liegt woanders)' if vr else 'Controller'}", flush=True)
                    g_an = griff[s].update(None if cp[s] is None else cp[s][1], frisch_k[s], tc)
                    if cp[s] is not None and kal[s].bereit:
                        hf = (ctrl_idx[s] + 1) | (1 << 8) | var | vr             # Treiber setzt Pose = Controller * Versatz (geringe Latenz)
                        teile.append(blob(out[s], hf, (kal[s].pm, kal[s].qm))); gekoppelt = True
                    elif g_an or (gehalten[s].update(None if cp[s] is None else cp[s][1], beruehrt(vs, ctrl_idx[s]), griff[s].an, tc) and not vr):   # gehalten: Griffhaltung, auch wenn die Kamera die Hand sieht
                        # (Controller-Test 2026-12-22: freie Kamerahand steckte im Controller, keine Kopplung -> nie die freie Hand neben dem Controller)
                        # (Headset-Test 2026-12-21: "zittert stark mit Controllern" - Finger am Controller sind verdeckt, Kamerahand sprang 16x hin und her)
                        teile.append(blob(griff[s].o, (ctrl_idx[s] + 1) | (1 << 8) | (handposen.GREIFEN << 16) | vr, (griff[s].pm, griff[s].qm))); gekoppelt = True
                    else: teile.append(blob(out[s], var | vr))
                fl = flags_von(einst) | (1 if gekoppelt else 0)
                mitschnitt.append((tc, found, [None if o is None else (o["pos"].copy(), o["quat"].copy()) for o in out],
                                   None if kp is None else (Rk.copy(), tk.copy()), [None if c is None else (c[0].copy(), c[1].copy()) for c in cp]))
                if len(mitschnitt) > 60000: del mitschnitt[:10000]   # fp7: 20000 (5,6 min) schnitt die ersten 6 Pinch-Schritte ab
                seq += 1; schreibe(mm, seq, teile, tc, fl); alter.append(time.perf_counter() - tc)
            except Exception as ex:                                  # ein fehlerhaftes Bild beendet den Dienst nicht
                fehler += 1; seq += 1; schreibe(mm, seq, [blob(None), blob(None)], tc, 0)
                if fehler <= 5 or fehler % 100 == 0: print(f"Fehler bei Bild {n} ({fehler}x): {type(ex).__name__}: {ex}", flush=True)
                continue
    except KeyboardInterrupt: pass
    finally:
        seq += 1; schreibe(mm, seq, [blob(None), blob(None)], time.perf_counter(), 0)
        if auf is not None: auf.zu()
        if kq is not None: kq.close(); print("Kinect ohne Kamerahand:", dict(kstat), flush=True); print("Kinect-Aufpasser: gezogen", pr.gezogen, "ersetzt", getattr(pr, "ersetzt", None), "eingemessen", pr.lage is not None, flush=True)
        try: k4.close() if k4 else cam.releaseVideoStreamingService(handle)
        except Exception: pass
        openvr.shutdown(); pool.shutdown()
        if isinstance(augen[0], AugeSicher):
            import auge_gpu
            for x in augen: x.a = None
            auge_gpu.schliesse()
        if sichere(mitschnitt, ziel): print("Mitschnitt:", ziel, flush=True)
        print("Zaehler:", tr.Z, "Bilder:", n, "in", round(time.perf_counter() - t0, 1), "s, Kopf", KOPF_Z, "Strom-Neustarts", neustarts, "Strom-Fehler", strom_fehler)

if __name__ == "__main__":
    sys.exit(main())

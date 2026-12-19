"""Live-Pruefung (SteamVR laeuft, Treiber psvr2hands aktiv, Dienst AUS): synthetische Haende in den Feed.
Teil A (Sense-Controller AUS):  Kamerahaende bekommen die Handrollen; Pose kommt an; SteamVR-Skelett nicht gespiegelt.
Teil B (Sense-Controller AN):   Sense-Controller haben die Handrollen (Menue/Tasten gehen), Kamerahaende nicht.
Exit 0 = alles bestanden, 1 = Fehler, 2 = nicht pruefbar (Headset/Controller nicht bereit innerhalb --warten)."""
import subprocess, argparse, mmap, os, sys, threading, time, numpy as np, openvr
HIER = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HIER)
import dienst, handposen
from retarget import Retargeter, q2m

ROLLE = {1: "links", 2: "rechts"}
def m(text, ok=None): print(("   " if ok is None else ("OK  " if ok else "FEHLER  ")) + text, flush=True); return ok

def synth(seite, R0, t0):
    """Zeigehand vor dem Kopf (Kopfraum: x rechts, y oben, -z vorn)."""
    rt = Retargeter(seite); L = handposen.VARIANTEN[[n for n, _ in handposen.VARIANTEN].index("zeigen")][1](seite) - rt.Pr[1]
    pos = t0 + R0 @ np.array([(-0.15, 0.15)[seite == "right"], -0.15, -0.40]); return rt.run(L @ R0.T + pos)

class Feed:
    def __init__(self, out):
        self.out, self.stop = out, False; self.mm = mmap.mmap(-1, dienst.FEED_SIZE, tagname=dienst.FEED_NAME)
        self.th = threading.Thread(target=self.lauf, daemon=True); self.th.start()
    def lauf(self):
        seq = 0
        while not self.stop:
            seq += 1
            # Treiber nimmt identische Daten als "nur gehalten" und laesst die Pose nach 0,25 s verfallen -> je Bild 0,1 mm Zitter
            o = [dict(h, pos=h["pos"] + np.array([1e-4 * (seq % 2), 0, 0])) for h in self.out]
            dienst.schreibe(self.mm, seq, [dienst.blob(o[0]), dienst.blob(o[1])], time.perf_counter(), 0); time.sleep(1 / 60)
        dienst.schreibe(self.mm, seq + 1, [dienst.blob(None), dienst.blob(None)], time.perf_counter(), 0)
    def zu(self): self.stop = True; self.th.join(1)

def geraete(vs):
    sense, haende = {}, {}
    for i in range(1, openvr.k_unMaxTrackedDeviceCount):
        if vs.getTrackedDeviceClass(i) != openvr.TrackedDeviceClass_Controller: continue
        mn = vs.getStringTrackedDeviceProperty(i, openvr.Prop_ModelNumber_String); s = 0 if "Left" in mn else 1
        (haende if vs.getStringTrackedDeviceProperty(i, openvr.Prop_TrackingSystemName_String) == "psvr2hands" else sense)[s] = i
    return sense, haende

def warte(bed, sek, text):
    t = time.time(); gesagt = False
    while not bed():
        if time.time() - t > sek: return False
        if not gesagt:
            m(text); gesagt = True
            # auch ins Headset sprechen: wer es aufhat, sieht die Konsole nicht
            try: subprocess.Popen([sys.executable, os.path.join(HIER, "ansage.py"), text.replace("Warte: bitte", "Bitte").replace("...", "").replace("AUS", "aus").replace("EIN", "ein")],
                                  creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            except OSError: pass
        time.sleep(0.5)
    return True

def skelett(inp, act, seite):
    h = inp.getActionHandle(f"/actions/demo/in/{seite}hand_anim"); fehler = None
    for _ in range(60):
        inp.updateActionState([act]); time.sleep(0.05)
        try:
            n = inp.getBoneCount(h); arr = (openvr.VRBoneTransform_t * n)()
            inp.getSkeletalBoneData(h, openvr.VRSkeletalTransformSpace_Model, openvr.VRSkeletalMotionRange_WithoutController, arr)
            return np.array([[arr[k].position.v[j] for j in range(3)] for k in range(n)]), None
        except Exception as ex: fehler = ex
    return None, fehler

def main():
    ap = argparse.ArgumentParser(); ap.add_argument("--warten", type=float, default=120.0); a = ap.parse_args()
    vs = openvr.init(openvr.VRApplication_Overlay); hmd = openvr.k_unTrackedDeviceIndex_Hmd; ok = True
    try:
        def getragen():
            p = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]
            return vs.getTrackedDeviceActivityLevel(hmd) in (openvr.k_EDeviceActivityLevel_UserInteraction, openvr.k_EDeviceActivityLevel_UserInteraction_Timeout) \
                and p.bPoseIsValid and p.eTrackingResult == openvr.TrackingResult_Running_OK
        if not warte(getragen, a.warten, "Warte: bitte Headset aufsetzen ..."):
            m("Headset blieb im Standby - nicht pruefbar"); return 2
        hp = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]; M0 = dienst.m34(hp.mDeviceToAbsoluteTracking.m)
        out = [synth("left", M0[:, :3], M0[:, 3]), synth("right", M0[:, :3], M0[:, 3])]; feed = Feed(out)
        try:
            time.sleep(1.0)   # Treiber meldet sie erst bei laufendem Feed an
            sense, haende = geraete(vs)
            if len(haende) != 2: m(f"Kamerahaende nicht gefunden ({haende}) - Treiber aktiv?", False); return 1
            print("\nTeil A: Sense-Controller AUS (Kamerahaende, Pose, Skelett)")
            if not warte(lambda: not any(vs.isTrackedDeviceConnected(i) for i in sense.values()), a.warten, "Warte: bitte beide Sense-Controller AUSschalten (PS-Taste lange druecken) ..."):
                m("Sense-Controller blieben an - Teil A nicht pruefbar"); return 2
            time.sleep(2.0)
            for s, i in sorted(haende.items()):
                r = vs.getControllerRoleForTrackedDeviceIndex(i); ok &= m(f"Kamerahand {ROLLE[s + 1]} hat Rolle {ROLLE.get(r, 'keine')}", r == s + 1)
            P = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, openvr.k_unMaxTrackedDeviceCount)
            for s, i in sorted(haende.items()):
                Mi = dienst.m34(P[i].mDeviceToAbsoluteTracking.m); e = np.linalg.norm(Mi[:, 3] - out[s]["pos"]) * 1000
                w = np.degrees(np.arccos(np.clip((np.trace(Mi[:, :3].T @ q2m(out[s]["quat"])) - 1) / 2, -1, 1)))
                ok &= m(f"Pose {ROLLE[s + 1]}: gueltig {bool(P[i].bPoseIsValid)}, Lage {e:.1f} mm, Drehung {w:.2f} Grad", bool(P[i].bPoseIsValid) and e < 5 and w < 1)
            inp = openvr.VRInput(); inp.setActionManifestPath(os.path.join(HIER, "treiber", "actions_ref.json"))
            act = openvr.VRActiveActionSet_t(); act.ulActionSet = inp.getActionSetHandle("/actions/demo")
            for s, seite in enumerate(("left", "right")):
                B, fehler = skelett(inp, act, seite)
                if B is None: ok &= m(f"Skelett {seite} nicht lesbar ({type(fehler).__name__})", False); continue
                Q = out[s]["lm"]; ib, il = [5, 10, 25], [4, 8, 20]
                normal = np.linalg.norm(B[ib] - Q[il], axis=1).mean(); spiegel = np.linalg.norm(B[ib] * [-1, 1, 1] - Q[il], axis=1).mean()
                ok &= m(f"Skelett {seite}: Fingerspitzen {normal * 1000:.0f} mm von Soll (gespiegelt waeren es {spiegel * 1000:.0f} mm)", normal < 0.02 and normal < spiegel)
            print("\nTeil B: Sense-Controller AN (Menue/Tasten muessen bei den Controllern bleiben)")
            if not warte(lambda: len(sense) == 2 and all(vs.isTrackedDeviceConnected(i) for i in sense.values()), a.warten, "Warte: bitte beide Sense-Controller EINschalten ..."):
                m("Sense-Controller nicht verbunden - Teil B nicht pruefbar"); return 2
            time.sleep(3.0)
            for s in (0, 1):
                inh = vs.getTrackedDeviceIndexForControllerRole(s + 1)
                ok &= m(f"Rolle {ROLLE[s + 1]} -> Geraet {inh} ({'Sense' if inh == sense.get(s) else 'Kamerahand' if inh == haende.get(s) else 'keins'})", inh == sense.get(s))
        finally: feed.zu()
    finally: openvr.shutdown()
    print("\nERGEBNIS:", "BESTANDEN" if ok else "NICHT BESTANDEN"); return 0 if ok else 1

if __name__ == "__main__": sys.exit(main())

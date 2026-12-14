"""Misst, was Spiele sehen: fragt ~120x/s die Posen von Kopf und beiden Hand-Geraeten (Standing-Universum) ab. poll_welt.py <Sekunden> <Ausgabe.npz>"""
import sys, time, numpy as np, openvr
DAUER = float(sys.argv[1]); AUS = sys.argv[2]
vs = openvr.init(openvr.VRApplication_Background)
def serial(i): return vs.getStringTrackedDeviceProperty(i, openvr.Prop_SerialNumber_String)
ids = {}
for i in range(openvr.k_unMaxTrackedDeviceCount):
    if vs.isTrackedDeviceConnected(i):
        try: s = serial(i)
        except Exception: continue
        if s == "PSVR2HAND_LEFT": ids[0] = i
        if s == "PSVR2HAND_RIGHT": ids[1] = i
print("Hand-Geraete:", ids)
rec = []; t0 = time.perf_counter()
while time.perf_counter() - t0 < DAUER:
    poses = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseStanding, 0, openvr.k_unMaxTrackedDeviceCount)
    row = [time.perf_counter() - t0]
    for i in (openvr.k_unTrackedDeviceIndex_Hmd, ids.get(0, -1), ids.get(1, -1)):
        if i < 0 or not poses[i].bPoseIsValid: row += [np.nan] * 12; continue
        m = poses[i].mDeviceToAbsoluteTracking.m; row += [m[r][c] for r in range(3) for c in range(4)]
    rec.append(row); time.sleep(0.006)
np.save(AUS, np.array(rec)); print("Messungen:", len(rec))
openvr.shutdown()

"""Treiber-Test ohne Kamera: schreibt eine feste Testhand je Seite in den Feed und prueft, dass SteamVR die Hand-Geraete dort meldet."""
import mmap, struct, time, json, threading, numpy as np, openvr

FEED_SIZE = 24 + 2 * (16 + 12 + 16 + 31 * 16 * 2)
ref = json.load(open("treiber/skeleton_referenz.json"))

def hand_blob(side, pos):
    b = ref[side]
    bones = b"".join(struct.pack("<4f", *[x * 100 for x in n["t"]], 1.0) for n in b)
    quats = b"".join(struct.pack("<4f", *n["q"]) for n in b)
    return struct.pack("<Iff", 1, 0.0, 0.0) + struct.pack("<f", 0.0) + struct.pack("<3f", *pos) + struct.pack("<4f", 0, 0, 0, 1) + bones + quats

mm = mmap.mmap(-1, FEED_SIZE, tagname="Local\\PSVR2HandTrackingFeed")
stop = False
def writer():
    seq = 0
    while not stop:
        seq += 1; mm.seek(8); mm.write(struct.pack("<I", seq * 2 - 1))          # ungerade: Schreibvorgang
        mm.seek(16); mm.write(struct.pack("<d", time.perf_counter()))
        mm.seek(24); mm.write(hand_blob("left", (-0.15, -0.10, -0.40)) + hand_blob("right", (0.15, -0.10, -0.40)))
        mm.seek(0); mm.write(struct.pack("<II", 0x31544850, 1))
        mm.seek(8); mm.write(struct.pack("<I", seq * 2))
        time.sleep(1 / 60)
assert len(hand_blob("left", (0, 0, 0))) == 16 + 12 + 16 + 31 * 32, len(hand_blob("left", (0, 0, 0)))
t = threading.Thread(target=writer, daemon=True); t.start()
vs = openvr.init(openvr.VRApplication_Background); time.sleep(1.0)
poses = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseStanding, 0, openvr.k_unMaxTrackedDeviceCount)
hmd = np.array([[poses[0].mDeviceToAbsoluteTracking.m[r][c] for c in range(4)] for r in range(3)])
for i in range(openvr.k_unMaxTrackedDeviceCount):
    if not vs.isTrackedDeviceConnected(i): continue
    ser = vs.getStringTrackedDeviceProperty(i, openvr.Prop_SerialNumber_String)
    if "PSVR2HAND" in ser:
        p = poses[i]; m = np.array([[p.mDeviceToAbsoluteTracking.m[r][c] for c in range(4)] for r in range(3)])
        rel = np.linalg.inv(np.vstack([hmd, [0, 0, 0, 1]]))[:3] @ np.append(m[:, 3], 1)
        print(ser, "id", i, "Pose gueltig:", bool(p.bPoseIsValid), "Ergebnis", p.eTrackingResult, "Position relativ zum Kopf (m):", np.round(rel, 3))
stop = True; openvr.shutdown()


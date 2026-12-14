"""Nur lesend: In welchem Universum liegt CameraVideoStreamFrameHeader_t.trackedDevicePose? Vergleicht mit Raw/Standing/Seated.
Aufruf: python probe_universum.py   (SteamVR muss laufen, kein Spiel)"""
import ctypes, time, numpy as np, openvr

def m(M): return np.array([[M.m[r][c] for c in range(4)] for r in range(3)])
vs = openvr.init(openvr.VRApplication_Background); cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
Z = m(vs.getRawZeroPoseToStandingAbsoluteTrackingPose()); print("RawZero->Standing:\n", np.round(Z, 4))
print("Gier Z (Grad):", round(float(np.degrees(np.arctan2(Z[0, 2], Z[2, 2]))), 1))
w, h, size = cam.getCameraFrameSize(hmd, 0); handle = cam.acquireVideoStreamingService(hmd); buf = (ctypes.c_ubyte * size)()
t0 = time.time(); hdr = None
while time.time() - t0 < 5:
    try: hdr = cam.getVideoStreamFrameBuffer(handle, 0, buf, size); break
    except Exception as e: err = e; time.sleep(0.05)
uni = {"raw": openvr.TrackingUniverseRawAndUncalibrated, "standing": openvr.TrackingUniverseStanding, "seated": openvr.TrackingUniverseSeated}
cur = {k: m(vs.getDeviceToAbsoluteTrackingPose(u, 0, 1)[0].mDeviceToAbsoluteTracking) for k, u in uni.items()}
if hdr is None: print("kein Kamerabild:", err)
else:
    P = m(hdr.trackedDevicePose.mDeviceToAbsoluteTracking); print("Header gueltig:", hdr.trackedDevicePose.bPoseIsValid, "Seq", hdr.nFrameSequence)
    for k, C in cur.items():
        dR = np.degrees(np.arccos(np.clip((np.trace(C[:, :3].T @ P[:, :3]) - 1) / 2, -1, 1)))
        print(f"Header vs {k:8s}: Abstand {np.linalg.norm(C[:, 3] - P[:, 3]) * 100:6.1f} cm, Winkel {dR:5.1f} Grad")
cam.releaseVideoStreamingService(handle); openvr.shutdown()

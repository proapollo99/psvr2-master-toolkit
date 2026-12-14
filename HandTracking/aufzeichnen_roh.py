"""Zeichnet DAUER s Rohbilder (Graustufen, beide Augen) + Kopf-Kamera-Matrizen + Zeitstempel fuer Offline-Versuche auf."""
import ctypes, sys, time, numpy as np, openvr
DAUER = float(sys.argv[1]); AUS = sys.argv[2]
vs = openvr.init(openvr.VRApplication_Background); cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, 0)
arr = (openvr.HmdMatrix34_t * 2)()
vs.getArrayTrackedDeviceProperty(hmd, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
np.save(AUS + "_zeit.npy", np.array([[[arr[i].m[r][c] for c in range(4)] for r in range(3)] for i in range(2)]))
maxn = int(DAUER * 62) + 20
mm = np.lib.format.open_memmap(AUS + "_bilder.npy", mode="w+", dtype=np.uint8, shape=(maxn, h, w))
handle = cam.acquireVideoStreamingService(hmd); buf = (ctypes.c_ubyte * size)(); last = -1; ts = []; t0 = time.perf_counter()
while time.perf_counter() - t0 < DAUER and len(ts) < maxn:
    try: hdr = cam.getVideoStreamFrameBuffer(handle, 0, buf, size)
    except Exception: time.sleep(0.003); continue
    if hdr.nFrameSequence == last: time.sleep(0.002); continue
    last = hdr.nFrameSequence; mm[len(ts)] = np.frombuffer(buf, np.uint8).reshape(h, w, 4)[:, :, 0]; ts.append(time.perf_counter() - t0)
mm.flush(); np.save(AUS + "_zeit.npy", np.array(ts))
try: cam.releaseVideoStreamingService(handle)
except Exception: pass
openvr.shutdown(); print("Bilder:", len(ts), "Bilder/s:", round(len(ts) / DAUER, 1))

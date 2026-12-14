"""Stereo-Handtracking-Test: nimmt DAUER Sekunden auf (entzerrter Stream), erkennt Hände pro Auge
mit MediaPipe, trianguliert 21 Punkte pro Hand in Kopfkoordinaten (Meter) und gibt Plausibilitätswerte aus."""
import openvr, ctypes, time, sys, numpy as np, cv2, mediapipe as mp
from mediapipe.tasks.python import vision, BaseOptions

DAUER = float(sys.argv[1]) if len(sys.argv) > 1 else 10.0
FT = openvr.VRTrackedCameraFrameType_Undistorted
opts = vision.HandLandmarkerOptions(
    base_options=BaseOptions(model_asset_path="modelle/hand_landmarker.task"),
    running_mode=vision.RunningMode.IMAGE, num_hands=2,
    min_hand_detection_confidence=0.3, min_hand_presence_confidence=0.3, min_tracking_confidence=0.3)
det = vision.HandLandmarker.create_from_options(opts)
clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))

openvr.init(openvr.VRApplication_Background)
vs = openvr.VRSystem(); cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, FT); E = w // 2
K = []; T = []
arr = (openvr.HmdMatrix34_t * 2)()
vs.getArrayTrackedDeviceProperty(hmd, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
for i in range(2):
    fl, c = cam.getCameraIntrinsics(hmd, i, FT)
    K.append((fl.v[0], fl.v[1], c.v[0], c.v[1]))
    T.append(np.array([[arr[i].m[r][c2] for c2 in range(4)] for r in range(3)]))

def ray(i, u, v):
    fx, fy, cx, cy = K[i]
    d = np.array([(u - cx) / fx, -(v - cy) / fy, -1.0])   # OpenVR: y nach oben, -z nach vorn
    d = T[i][:, :3] @ (d / np.linalg.norm(d))
    return T[i][:, 3], d

def triangulate(o0, d0, o1, d1):
    A = np.stack([d0, -d1], 1); b = o1 - o0
    s = np.linalg.lstsq(A, b, rcond=None)[0]
    p0 = o0 + s[0] * d0; p1 = o1 + s[1] * d1
    return (p0 + p1) / 2, np.linalg.norm(p0 - p1), s

handle = cam.acquireVideoStreamingService(hmd)
buf = (ctypes.c_ubyte * size)(); seen = set(); t0 = time.perf_counter()
res = []   # pro Frame: Liste von (label, 21x3 Punkte, mittlerer Strahlabstand, Anteil gültiger Tiefen)
nframes = 0; tms = []
while time.perf_counter() - t0 < DAUER:
    try: hdr = cam.getVideoStreamFrameBuffer(handle, FT, buf, size)
    except Exception: time.sleep(0.005); continue
    if hdr.nFrameSequence in seen: time.sleep(0.002); continue
    seen.add(hdr.nFrameSequence); nframes += 1
    ts = time.perf_counter()
    g = np.frombuffer(buf, np.uint8).reshape(h, w, 4)[:, :, 0]
    found = {}
    for e in (0, 1):
        eye = clahe.apply(np.ascontiguousarray(g[:, e * E:(e + 1) * E]))
        r = det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(eye, cv2.COLOR_GRAY2RGB)))
        for lm, hd in zip(r.hand_landmarks, r.handedness):
            found.setdefault(hd[0].category_name, [None, None])[e] = np.array([[p.x * E, p.y * h] for p in lm])
    for label, (a, b) in found.items():
        if a is None or b is None: continue
        pts = []; gaps = []; ok = 0
        for k in range(21):
            o0, d0 = ray(0, *a[k]); o1, d1 = ray(1, *b[k])
            p, gap, s = triangulate(o0, d0, o1, d1)
            pts.append(p); gaps.append(gap); ok += int(s[0] > 0 and s[1] > 0)
        res.append((label, np.array(pts), float(np.mean(gaps)), ok / 21))
    tms.append((time.perf_counter() - ts) * 1000)
cam.releaseVideoStreamingService(handle); openvr.shutdown()

print(f"Stereo-Frames: {nframes}, Frames mit triangulierter Hand: {len(res)}")
print(f"Zeit pro Frame (2 Augen + 3D): Median {np.median(tms):.1f} ms, p95 {np.percentile(tms, 95):.1f} ms")
if res:
    P = np.array([r[1] for r in res])
    dist = np.linalg.norm(P[:, 0], axis=1)                      # Handgelenk-Abstand zum Kopfursprung
    palm = np.linalg.norm(P[:, 9] - P[:, 0], axis=1)           # Handgelenk -> Mittelfinger-Grundgelenk
    gap = np.array([r[2] for r in res]); okr = np.array([r[3] for r in res])
    np.save("aufnahmen/hand3d.npy", P)
    print(f"Handgelenk-Abstand vom Kopf: Median {np.median(dist):.2f} m (Bereich {dist.min():.2f} bis {dist.max():.2f})")
    print(f"Laenge Handgelenk-Mittelfingergrundgelenk: Median {np.median(palm)*100:.1f} cm (Erwartung etwa 8 bis 11 cm)")
    print(f"Mittlerer Strahlabstand: Median {np.median(gap)*1000:.1f} mm, Punkte vor den Kameras: {100*okr.mean():.0f} %")

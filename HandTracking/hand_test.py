import openvr, ctypes, time, numpy as np, cv2, mediapipe as mp, sys
from mediapipe.tasks.python import vision, BaseOptions

DAUER = float(sys.argv[1]) if len(sys.argv) > 1 else 12.0
opts = vision.HandLandmarkerOptions(
    base_options=BaseOptions(model_asset_path="modelle/hand_landmarker.task"),
    running_mode=vision.RunningMode.IMAGE, num_hands=2,
    min_hand_detection_confidence=0.3, min_hand_presence_confidence=0.3, min_tracking_confidence=0.3)
det = vision.HandLandmarker.create_from_options(opts)
clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))

def boost(g):
    return clahe.apply(g)

def detect(gray):
    rgb = cv2.cvtColor(gray, cv2.COLOR_GRAY2RGB)
    t = time.perf_counter()
    r = det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb))
    return r, (time.perf_counter() - t) * 1000

def draw(gray, r):
    img = cv2.cvtColor(gray, cv2.COLOR_GRAY2BGR)
    for hand in r.hand_landmarks:
        pts = [(int(p.x * gray.shape[1]), int(p.y * gray.shape[0])) for p in hand]
        for c in vision.HandLandmarksConnections.HAND_CONNECTIONS:
            cv2.line(img, pts[c.start], pts[c.end], (0, 255, 0), 2)
        for p in pts: cv2.circle(img, p, 4, (0, 0, 255), -1)
    return img

openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, 0)
handle = cam.acquireVideoStreamingService(hmd)
buf = (ctypes.c_ubyte * size)()
stat = {v: {"frames": 0, "treffer": 0, "ms": []} for v in ("roh", "aufgehellt")}
seen = set(); saved = {"roh": 0, "aufgehellt": 0}; t0 = time.perf_counter(); capt = 0
while time.perf_counter() - t0 < DAUER:
    try:
        hdr = cam.getVideoStreamFrameBuffer(handle, 0, buf, size)
    except Exception:
        time.sleep(0.005); continue
    if hdr.nFrameSequence in seen:
        time.sleep(0.002); continue
    seen.add(hdr.nFrameSequence); capt += 1
    gray = np.frombuffer(buf, np.uint8).reshape(h, w, 4)[:, :, 0].copy()
    for eye in (gray[:, :w // 2], gray[:, w // 2:]):
        eye = np.ascontiguousarray(eye)
        for name, img in (("roh", eye), ("aufgehellt", boost(eye))):
            r, ms = detect(img)
            s = stat[name]; s["frames"] += 1; s["ms"].append(ms)
            if r.hand_landmarks:
                s["treffer"] += 1
                if saved[name] < 4 and capt % 5 == 0:
                    cv2.imwrite(f"aufnahmen/hand_{name}_{saved[name]}.png", draw(img, r)); saved[name] += 1
cam.releaseVideoStreamingService(handle); openvr.shutdown()
dur = time.perf_counter() - t0
print(f"Verarbeitete Stereo-Frames: {capt} in {dur:.1f} s ({capt/dur:.1f}/s)")
for n, s in stat.items():
    ms = np.array(s["ms"])
    print(f"{n}: Augenbilder {s['frames']}, mit Hand {s['treffer']} ({100*s['treffer']/max(1,s['frames']):.1f} %), Erkennung ms Median {np.median(ms):.1f}, p95 {np.percentile(ms,95):.1f}")


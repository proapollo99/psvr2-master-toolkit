"""Nimmt DAUER Sekunden den Rohstream (verzerrt) auf, erkennt Haende je Auge und speichert die Pixel-Landmarks."""
import openvr, ctypes, time, sys, json, numpy as np, cv2, mediapipe as mp
from mediapipe.tasks.python import vision, BaseOptions
DAUER = float(sys.argv[1]) if len(sys.argv) > 1 else 10.0
AUS = sys.argv[2] if len(sys.argv) > 2 else "aufnahmen/landmarks.json"
opts = vision.HandLandmarkerOptions(base_options=BaseOptions(model_asset_path="modelle/hand_landmarker.task"),
    running_mode=vision.RunningMode.IMAGE, num_hands=2, min_hand_detection_confidence=0.3, min_hand_presence_confidence=0.3, min_tracking_confidence=0.3)
det = vision.HandLandmarker.create_from_options(opts)
clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))
vs = openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, 0); E = w // 2
arr = (openvr.HmdMatrix34_t * 2)()
vs.getArrayTrackedDeviceProperty(hmd, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
T = [[[arr[i].m[r][c] for c in range(4)] for r in range(3)] for i in range(2)]
handle = cam.acquireVideoStreamingService(hmd); buf = (ctypes.c_ubyte * size)(); seen = set(); frames = []; t0 = time.perf_counter(); saved = 0
while time.perf_counter() - t0 < DAUER:
    try: hdr = cam.getVideoStreamFrameBuffer(handle, 0, buf, size)
    except Exception: time.sleep(0.005); continue
    if hdr.nFrameSequence in seen: time.sleep(0.002); continue
    seen.add(hdr.nFrameSequence)
    g = np.frombuffer(buf, np.uint8).reshape(h, w, 4)[:, :, 0]
    rec = {"seq": int(hdr.nFrameSequence), "t": time.perf_counter() - t0, "eyes": [[], []]}
    for e in (0, 1):
        eye = clahe.apply(np.ascontiguousarray(g[:, e * E:(e + 1) * E]))
        r = det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=cv2.cvtColor(eye, cv2.COLOR_GRAY2RGB)))
        for lm, hd in zip(r.hand_landmarks, r.handedness):
            rec["eyes"][e].append({"label": hd[0].category_name, "score": float(hd[0].score), "px": [[p.x * E, p.y * h] for p in lm]})
    frames.append(rec)
json.dump({"T": T, "E": E, "h": h, "frames": frames}, open(AUS, "w"))
try: cam.releaseVideoStreamingService(handle)
except Exception as ex: print("Hinweis: Release meldet", type(ex).__name__)
openvr.shutdown()
n2 = sum(1 for f in frames if f["eyes"][0] and f["eyes"][1])
print(f"Frames: {len(frames)}, mit Hand in beiden Augen: {n2}, in mindestens einem Auge: {sum(1 for f in frames if f['eyes'][0] or f['eyes'][1])}")


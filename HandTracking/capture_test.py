import openvr, ctypes, time, numpy as np, cv2, sys
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera()
hmd = openvr.k_unTrackedDeviceIndex_Hmd
ftype = openvr.VRTrackedCameraFrameType_Distorted
w, h, size = cam.getCameraFrameSize(hmd, ftype)
handle = cam.acquireVideoStreamingService(hmd)
buf = (ctypes.c_ubyte * size)()
hdr = None
seqs, times, lat = [], [], []
t0 = time.perf_counter(); saved = 0
while time.perf_counter() - t0 < 5.0:
    try:
        hdr = cam.getVideoStreamFrameBuffer(handle, ftype, buf, size)
    except Exception as e:
        if "NoFrame" in type(e).__name__ or "NoFrame" in str(e):
            time.sleep(0.01); continue
        print("Fehler:", type(e).__name__, e); break
    seqs.append(hdr.nFrameSequence); times.append(time.perf_counter())
    if len(seqs) in (30, 120):
        img = np.frombuffer(buf, np.uint8).reshape(h, w, 4).copy()
        cv2.imwrite(f"aufnahmen/frame_{len(seqs)}.png", img[:, :, :3])
        ch = [float(img[:, :, i].mean()) for i in range(4)]
        diff = float(np.abs(img[:, :, 0].astype(int) - img[:, :, 1].astype(int)).mean())
        print("Frame", len(seqs), "Kanal-Mittel RGBA:", ch, "mittl. Abw. R-G:", diff)
    time.sleep(0.004)
cam.releaseVideoStreamingService(handle)
uniq = sorted(set(seqs))
dur = times[-1] - times[0]
print("Aufrufe:", len(seqs), "eindeutige Frames:", len(uniq), "Dauer s:", round(dur, 2), "Frames/s:", round(len(uniq) / dur, 1))
print("Header: Breite", hdr.nWidth, "Hoehe", hdr.nHeight, "Bytes/Pixel", hdr.nBytesPerPixel, "Seq", hdr.nFrameSequence)
for cidx in (0, 1):
    try:
        fl, c = cam.getCameraIntrinsics(hmd, cidx, ftype)
        print("Kamera", cidx, "Brennweite", (fl.v[0], fl.v[1]), "Mitte", (c.v[0], c.v[1]))
    except Exception as e:
        print("Intrinsics", cidx, "Fehler:", type(e).__name__, e)
openvr.shutdown()


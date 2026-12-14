import openvr, ctypes, time, json
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, 0)
handle = cam.acquireVideoStreamingService(hmd)
buf = (ctypes.c_ubyte * size)(); got = False
for i in range(150):
    try:
        cam.getVideoStreamFrameBuffer(handle, 0, buf, size); got = True; break
    except Exception: time.sleep(0.02)
print("Frame erhalten:", got)
for ft in (0, 1, 2):
    for ci in (0, 1):
        try:
            fl, c = cam.getCameraIntrinsics(hmd, ci, ft)
            print("frameType", ft, "Kamera", ci, "f=", (round(fl.v[0],2), round(fl.v[1],2)), "c=", (round(c.v[0],2), round(c.v[1],2)))
        except Exception as e:
            print("frameType", ft, "Kamera", ci, type(e).__name__)
cam.releaseVideoStreamingService(handle); openvr.shutdown()

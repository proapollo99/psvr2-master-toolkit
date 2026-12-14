import openvr, ctypes, time
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera()
hmd = openvr.k_unTrackedDeviceIndex_Hmd
w, h, size = cam.getCameraFrameSize(hmd, 0)
handle = cam.acquireVideoStreamingService(hmd)
print("handle:", handle)
buf = (ctypes.c_ubyte * size)()
last = None
for i in range(300):
    try:
        hdr = cam.getVideoStreamFrameBuffer(handle, 0, buf, size)
        print("Frame ok nach", i, "Versuchen, Seq", hdr.nFrameSequence, hdr.nWidth, hdr.nHeight); break
    except Exception as e:
        m = type(e).__name__ + ": " + str(e)
        if m != last: print(i, m); last = m
    time.sleep(0.02)
else:
    print("kein Frame in 6 s")
cam.releaseVideoStreamingService(handle)
openvr.shutdown()

import openvr, ctypes, time, numpy as np, cv2
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
for ft in (0, 1, 2):
    w, h, size = cam.getCameraFrameSize(hmd, ft)
    handle = cam.acquireVideoStreamingService(hmd); buf = (ctypes.c_ubyte * size)()
    for i in range(200):
        try: cam.getVideoStreamFrameBuffer(handle, ft, buf, size); break
        except Exception: time.sleep(0.02)
    for _ in range(10): 
        try: cam.getVideoStreamFrameBuffer(handle, ft, buf, size)
        except Exception: pass
        time.sleep(0.02)
    g = np.frombuffer(buf, np.uint8).reshape(h, w, 4)[:, :, 0]
    cv2.imwrite(f"aufnahmen/typ{ft}.png", cv2.createCLAHE(3.0, (8, 8)).apply(np.ascontiguousarray(g[:, :w // 2])))
    cam.releaseVideoStreamingService(handle)
openvr.shutdown(); print("ok")

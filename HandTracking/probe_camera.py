import openvr, inspect, sys
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera()
print("hasCamera:", cam.hasCamera(openvr.k_unTrackedDeviceIndex_Hmd))
for name in ("VRTrackedCameraFrameType_Distorted","VRTrackedCameraFrameType_Undistorted","VRTrackedCameraFrameType_MaximumUndistorted"):
    t = getattr(openvr, name, None)
    try:
        print(name, t, cam.getCameraFrameSize(openvr.k_unTrackedDeviceIndex_Hmd, t))
    except Exception as e:
        print(name, "Fehler:", e)
for m in ("getVideoStreamTextureD3D11","getVideoStreamFrameBuffer","acquireVideoStreamingService","getCameraIntrinsics","getCameraProjection"):
    f = getattr(cam, m, None)
    print(m, "vorhanden" if f else "fehlt", (f.__doc__ or "").strip().splitlines()[:1] if f else "")
openvr.shutdown()

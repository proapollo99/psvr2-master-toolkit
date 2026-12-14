import openvr, ctypes, json
openvr.init(openvr.VRApplication_Background)
cam = openvr.VRTrackedCamera(); hmd = openvr.k_unTrackedDeviceIndex_Hmd
addr = ctypes.cast(cam.function_table.getCameraIntrinsics, ctypes.c_void_p).value
proto = ctypes.CFUNCTYPE(ctypes.c_int, ctypes.c_uint32, ctypes.c_uint32, ctypes.c_int,
    ctypes.POINTER(openvr.HmdVector2_t), ctypes.POINTER(openvr.HmdVector2_t), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_double))
fn = proto(addr)
out = {}
for ft in (0, 1):
    for ci in (0, 1):
        fl = openvr.HmdVector2_t(); c = openvr.HmdVector2_t(); dt = ctypes.c_int(-1); co = (ctypes.c_double * 32)()
        err = fn(hmd, ci, ft, ctypes.byref(fl), ctypes.byref(c), ctypes.byref(dt), co)
        print("frameType", ft, "Kamera", ci, "Fehlercode", err, "f=", (round(fl.v[0], 3), round(fl.v[1], 3)), "c=", (round(c.v[0], 3), round(c.v[1], 3)), "Typ", dt.value, "Koeff", [round(x, 6) for x in co[:10]])
        if err == 0 and ft == 0: out[ci] = {"f": [fl.v[0], fl.v[1]], "c": [c.v[0], c.v[1]], "typ": dt.value, "koeff": list(co)}
json.dump(out, open("aufnahmen/intrinsics_distorted.json", "w"))
openvr.shutdown()

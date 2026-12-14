import openvr, ctypes, numpy as np
vs = openvr.init(openvr.VRApplication_Background)
hmd = openvr.k_unTrackedDeviceIndex_Hmd
arr = (openvr.HmdMatrix34_t * 2)()
try:
    n = vs.getArrayTrackedDeviceProperty(hmd, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
    print("Bytes geliefert:", n)
    for i in range(2):
        a = np.array([[arr[i].m[r][c] for c in range(4)] for r in range(3)])
        print("Kamera", i, "Kamera->Kopf:\n", np.round(a, 4))
except Exception as e: print("Fehler:", type(e).__name__, e)
openvr.shutdown()


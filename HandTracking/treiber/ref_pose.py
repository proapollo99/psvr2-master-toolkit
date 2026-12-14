import openvr, ctypes, json, os
import sys; mode = getattr(openvr, sys.argv[1]); openvr.init(mode)
inp = openvr.VRInput()
print("Manifest:", inp.setActionManifestPath(os.path.abspath("actions_ref.json")))
out = {}
for side in ("left", "right"):
    h = inp.getActionHandle(f"/actions/demo/in/{side}hand_anim")
    n = inp.getBoneCount(h)
    names = [inp.getBoneName(h, i) for i in range(n)]
    par = (ctypes.c_int32 * n)(); inp.getBoneHierarchy(h, par, n) if False else None
    arr = (openvr.VRBoneTransform_t * n)()
    inp.getSkeletalReferenceTransforms(h, openvr.VRSkeletalTransformSpace_Parent, openvr.VRSkeletalReferencePose_OpenHand, arr)
    bones = [{"name": names[i], "t": [arr[i].position.v[k] for k in range(3)], "q": [arr[i].orientation.x, arr[i].orientation.y, arr[i].orientation.z, arr[i].orientation.w]} for i in range(n)]
    out[side] = bones
    print(side, n, "Knochen")
    if side == "right":
        for i, b in enumerate(bones): print(i, b["name"], [round(x, 4) for x in b["t"]], [round(x, 3) for x in b["q"]])
json.dump(out, open("skeleton_openhand_parent.json", "w"), indent=1)
openvr.shutdown()


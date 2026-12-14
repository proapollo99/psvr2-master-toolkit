import json, struct
p = r"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\resources\skeletons\vr_glove_right_skeleton.glb"
d = open(p, "rb").read(); clen, _ = struct.unpack_from("<I4s", d, 12); g = json.loads(d[20:20 + clen])
print("Szenen:", g["scenes"], "Skin-Skeleton:", g["skins"][0].get("skeleton"), "Joints[0:3]:", g["skins"][0]["joints"][:3])
for i, n in enumerate(g["nodes"]):
    extra = {k: v for k, v in n.items() if k not in ("name", "children")}
    if i < 4 or "scale" in n or "matrix" in n: print(i, n.get("name"), extra)
print("Asset:", g.get("asset"))

import json, struct, sys
base = r"C:\Program Files (x86)\Steam\steamapps\common\SteamVR\resources\skeletons"
out = {}
for side in ("left", "right"):
    data = open(f"{base}\\vr_glove_{side}_skeleton.glb", "rb").read()
    magic, ver, length = struct.unpack_from("<4sII", data, 0)
    clen, ctype = struct.unpack_from("<I4s", data, 12)
    g = json.loads(data[20:20 + clen])
    nodes = g["nodes"]
    parent = {c: i for i, n in enumerate(nodes) for c in n.get("children", [])}
    # Reihenfolge aus dem Skin (joints), falls vorhanden, sonst Knotenreihenfolge
    joints = g["skins"][0]["joints"] if g.get("skins") else list(range(len(nodes)))
    names = [nodes[j].get("name") for j in joints]
    idx = {j: k for k, j in enumerate(joints)}
    bones = []
    for k, j in enumerate(joints):
        n = nodes[j]
        bones.append({"name": n.get("name"), "parent": idx.get(parent.get(j), -1), "t": n.get("translation", [0, 0, 0]), "q": n.get("rotation", [0, 0, 0, 1])})
    out[side] = bones
    print(side, "Knoten:", len(nodes), "Joints:", len(joints), "Skins:", len(g.get("skins", [])))
    if side == "right":
        for k, b in enumerate(bones): print(k, b["name"], "Eltern", b["parent"], [round(x, 4) for x in b["t"]], [round(x, 3) for x in b["q"]])
json.dump(out, open("treiber/skeleton_referenz.json", "w"), indent=1)

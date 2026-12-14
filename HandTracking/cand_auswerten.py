import re, numpy as np, sys
L = {"links": [], "rechts": []}
for line in open("aufnahmen/probe.txt", encoding="utf-16"):
    m = re.match(r"(links|rechts): aktiv=1 Handgelenk\(([-\d. ]+)\) Daumenspitze\(([-\d. ]+)\) Zeigefingerspitze\(([-\d. ]+)\) Mittelfingerspitze\(([-\d. ]+)\)", line)
    if m: L[m.group(1)].append([np.array(list(map(float, g.split()))) for g in m.groups()[1:]])
n = min(len(L["links"]), len(L["rechts"]))
names = ["rechts<-rechts", "rechts<-rechts Ry180", "rechts<-links Ry180", "rechts<-links"]
seen = {}
for i in range(n):
    wl, wr = L["links"][i][0], L["rechts"][i][0]
    r = wr - wl; r[1] = 0; r /= np.linalg.norm(r); u = np.array([0, 1.0, 0]); f = np.cross(u, r)
    k = int(round((-0.10 - (wr[1] - 0)) * 0)) if False else None
    seen.setdefault(round(wr[1], 2), []).append((r, u, f, L["rechts"][i], L["links"][i]))
ys = sorted(seen, reverse=True)
for idx, y in enumerate(ys):
    r, u, f, rh, lh = seen[y][-1]
    def rel(hand, a): d = hand[a] - hand[0]; return np.round([d @ r, d @ u, d @ f], 3)
    print(f"Kandidat {idx} ({names[idx] if idx < len(names) else '?'}), Handgelenk-y {y}: rechte Hand in (rechts, oben, vorn) relativ zum Handgelenk:")
    print("   Daumenspitze", rel(rh, 1), "Zeigefingerspitze", rel(rh, 2), "Mittelfingerspitze", rel(rh, 3))
    print("   linke Hand: Daumenspitze", rel(lh, 1), "Zeigefingerspitze", rel(lh, 2), "Mittelfingerspitze", rel(lh, 3))


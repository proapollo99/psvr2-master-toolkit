import json, numpy as np
def qmul(a, b):
    x1,y1,z1,w1 = a; x2,y2,z2,w2 = b
    return np.array([w1*x2+x1*w2+y1*z2-z1*y2, w1*y2-x1*z2+y1*w2+z1*x2, w1*z2+x1*y2-y1*x2+z1*w2, w1*w2-x1*x2-y1*y2-z1*z2])
def qrot(q, v):
    qi = np.array([-q[0], -q[1], -q[2], q[3]]); return qmul(qmul(q, np.array([*v, 0.0])), qi)[:3]
R = json.load(open("skeleton_referenz.json"))
for side in ("right", "left"):
    b = R[side]; W = []
    for i, n in enumerate(b):
        t = np.array(n["t"]) * 100.0; q = np.array(n["q"])
        if n["parent"] < 0: W.append((t, q))
        else:
            pt, pq = W[n["parent"]]; W.append((pt + qrot(pq, t), qmul(pq, q)))
    P = np.array([w[0] for w in W]); names = [n["name"] for n in b]
    def p(s): return P[[k for k, nm in enumerate(names) if nm == s][0]]
    wrist = P[1]; mid_end = [P[k] for k, nm in enumerate(names) if "middle" in nm and nm.endswith("_end")][0]
    idx_m = [P[k] for k, nm in enumerate(names) if "index_0" in nm][0]; pk_m = [P[k] for k, nm in enumerate(names) if "pinky_0" in nm][0]
    th = [P[k] for k, nm in enumerate(names) if "thumb_0" in nm][0]
    print(side, "Handlaenge Handgelenk->Mittelfingerspitze [m]:", np.round(mid_end - wrist, 3), "Betrag", round(float(np.linalg.norm(mid_end - wrist)), 3))
    print("  Zeigefinger-Grundgelenk minus Kleinfinger-Grundgelenk:", np.round(idx_m - pk_m, 3), " Daumenbasis:", np.round(th - wrist, 3))

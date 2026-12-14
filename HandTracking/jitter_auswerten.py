import numpy as np
d = np.load("aufnahmen/jitter.npz")

def jit(a):
    p = np.asarray(a)[:, 1:]; k = 9
    if len(p) < 3 * k: return None
    sm = np.stack([np.convolve(p[:, i], np.ones(k) / k, "same") for i in range(3)], 1)
    return round(float(np.sqrt(((p - sm)[k:-k] ** 2).sum(1).mean()) * 1000), 2)

for s in (0, 1):
    r = np.asarray(d[f"roh{s}"]); f = np.asarray(d[f"fil{s}"])
    if len(r) < 40: print("Hand", s, "zu wenig Daten"); continue
    t = r[:, 0] - r[0, 0]
    for nm, m in (("ruhig", t < 13), ("bewegt", t > 15)):
        print("Hand", s, nm, "Zittern roh mm:", jit(r[m]), "gefiltert mm:", jit(f[m]), "Messungen:", int(m.sum()))

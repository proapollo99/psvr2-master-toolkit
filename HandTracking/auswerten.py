"""Rechnet gespeicherte Landmarks mit der Treiber-Kalibrierung in 3D (Kopfkoordinaten, Meter) um und prueft die Plausibilitaet."""
import json, sys, numpy as np
DATEI = sys.argv[1] if len(sys.argv) > 1 else "aufnahmen/landmarks.json"
cal = json.load(open("kalibrierung.json")); D = json.load(open(DATEI)); E, H = D["E"], D["h"]
T = [np.array(t) for t in D["T"]]

def rotm(ax, ang):
    x, y, z = ax; s, c = np.sin(ang), np.cos(ang); t = 1 - c
    return np.array([t*x*x + c, t*x*y + s*z, t*x*z - s*y, t*x*y - s*z, t*y*y + c, t*y*z + s*x, t*x*z + s*y, t*y*z - s*x, t*z*z + c])

def distort(p, x, y):
    r2 = x*x + y*y
    k1, k2, k3, k4, k5, k6 = p[0], p[1], p[4], p[14], p[15], p[16]
    d1, d2, d3, d4, d5, d6 = p[5], p[6], p[7], p[17], p[18], p[19]
    r8 = r2**4; r10 = r2**5
    num = ((k3*r2 + k2)*r2 + k1)*r2 + k6*r10*r2 + k5*r10 + k4*r8 + 1
    den = ((d3*r2 + d2)*r2 + d1)*r2 + d6*r10*r2 + d5*r10 + d4*r8 + 1
    f = num / den
    p1, p2, c1, c2, c3, c4 = p[2], p[3], p[8], p[9], p[10], p[11]
    xd = ((c2*r2 + c1)*r2) + (2*x*x + r2)*p2 + 2*x*y*p1 + f*x
    yd = ((c4*r2 + c3)*r2) + (2*y*y + r2)*p1 + 2*x*y*p2 + f*y
    Rx = rotm((1, 0, 0), p[12]); Ry = rotm((0, 1, 0), p[13])
    R = (Ry.reshape(3, 3) @ Rx.reshape(3, 3)).reshape(9)
    xr = R[0]*xd + R[1]*yd + R[2]; yr = R[3]*xd + R[4]*yd + R[5]; zr = R[6]*xd + R[7]*yd + R[8]
    return xr / zr, yr / zr

def undistort(p, xt, yt, iters=60):
    """Loest distort(x,y) = (xt,yt) per gedaempftem Newton-Verfahren. Startwert: Zielpunkt."""
    x, y = xt.copy(), yt.copy(); eps = 1e-6
    for _ in range(iters):
        fx, fy = distort(p, x, y); rx, ry = fx - xt, fy - yt
        fxx, fyx = distort(p, x + eps, y); fxy, fyy = distort(p, x, y + eps)
        a, b, c, d = (fxx - fx)/eps, (fxy - fx)/eps, (fyx - fy)/eps, (fyy - fy)/eps
        det = a*d - b*c; det = np.where(np.abs(det) < 1e-12, 1e-12, det)
        dx = (d*rx - b*ry) / det; dy = (-c*rx + a*ry) / det
        x -= 0.7 * dx; y -= 0.7 * dy
    fx, fy = distort(p, x, y)
    return x, y, np.hypot(fx - xt, fy - yt)

def rays(cam, px, flip_cx):
    c = cal[str(cam)]; cx = (1016 - c["cx"]) if (flip_cx and cam == 1) else c["cx"]
    xt = (px[:, 0] - cx) / c["fx"]; yt = (px[:, 1] - c["cy"]) / c["fy"]
    x, y, res = undistort(np.array(c["p"]), xt, yt)
    d = np.stack([x, -y, -np.ones_like(x)], 1)          # OpenVR: y nach oben, -z nach vorn
    d /= np.linalg.norm(d, axis=1, keepdims=True)
    return (T[cam][:, :3] @ d.T).T, T[cam][:, 3], res

def tri(o0, d0, o1, d1):
    out, gaps, front = [], [], []
    for a, b in zip(d0, d1):
        A = np.stack([a, -b], 1); s = np.linalg.lstsq(A, o1 - o0, rcond=None)[0]
        p0 = o0 + s[0]*a; p1 = o1 + s[1]*b
        out.append((p0 + p1)/2); gaps.append(np.linalg.norm(p0 - p1)); front.append(s[0] > 0 and s[1] > 0)
    return np.array(out), np.array(gaps), np.array(front)

def lauf(flip):
    P, G, F, RES = [], [], [], []
    for f in D["frames"]:
        l, r = {h["label"]: h for h in f["eyes"][0]}, {h["label"]: h for h in f["eyes"][1]}
        for lab in set(l) & set(r):
            d0, o0, r0 = rays(0, np.array(l[lab]["px"]), flip); d1, o1, r1 = rays(1, np.array(r[lab]["px"]), flip)
            p, g, fr = tri(o0, d0, o1, d1); P.append(p); G.append(g.mean()); F.append(fr.mean()); RES.append(max(r0.max(), r1.max()))
    return np.array(P), np.array(G), np.array(F), np.array(RES)

for flip in (False, True):
    P, G, F, RES = lauf(flip)
    print(f"--- Variante cx der rechten Kamera gespiegelt: {flip}")
    if len(P) == 0: print("keine Haende in beiden Augen"); continue
    wr = np.linalg.norm(P[:, 0], axis=1); palm = np.linalg.norm(P[:, 9] - P[:, 0], axis=1); mid = np.linalg.norm(P[:, 12] - P[:, 9], axis=1)
    print(f"Haende (beide Augen): {len(P)}, Undistort-Residuum max {np.nanmax(RES):.2e}")
    print(f"Handgelenk-Abstand zum Kopf: Median {np.median(wr):.2f} m ({wr.min():.2f} bis {wr.max():.2f})")
    print(f"Handgelenk bis Mittelfinger-Grundgelenk: Median {np.median(palm)*100:.1f} cm (erwartet 8 bis 11)")
    print(f"Mittelfinger-Grundgelenk bis Spitze: Median {np.median(mid)*100:.1f} cm (erwartet 7 bis 10)")
    print(f"Strahlabstand: Median {np.median(G)*1000:.1f} mm, Punkte vor den Kameras: {100*F.mean():.0f} %")
    if not flip: np.save("aufnahmen/hand3d.npy", P)

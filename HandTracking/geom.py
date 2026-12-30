"""Geometrie aus auswerten.py: Entzerren, Strahlen, Triangulation. T (Kamera->Kopf, 2x 3x4) vor Benutzung setzen."""
import json, os, numpy as np
cal = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "kalibrierung.json")))
T = None
LOCH = None      # (f, cx, cy, Bildgroesse): 640er Lochkamera-Bilder der vier Kameras (kamera4.py), sonst Fischauge (BC4)

def lochkamera(pfad=os.path.join(os.path.dirname(os.path.abspath(__file__)), "kamera4_T.json")):
    """Auf die vier entzerrten 640er Kameras umschalten: T aus kamera4_einmessen.py (Kamera 0..3, Kopfraum wie bisher)."""
    global T, LOCH
    k = json.load(open(pfad))["T"]; T = [np.array(k[str(c)]) for c in range(4)]; LOCH = (349.0, 320.0, 320.0, 640)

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

_TAB = {}
TAB_N = 4      # px: Rasterweite der Strahlentabelle

def _tabelle(cam, flip_cx):
    """Entzerrte Strahlen (x, y, Rest) auf einem Pixelraster; einmal je Auge berechnet. Vorher lief das Newton-Verfahren fuer jede Hand
    in jedem Bild (mehrere ms je Aufruf) und war der groesste Teil der Rechenzeit des Dienstes (Live-Test 2026-12-19: 17 Bilder/s)."""
    k = (cam, bool(flip_cx))
    if k not in _TAB:
        c = cal[str(cam)]; cx = (1016 - c["cx"]) if (flip_cx and cam == 1) else c["cx"]
        g = np.arange(-64, 1016 + 64 + TAB_N, TAB_N, dtype=float); X, Y = np.meshgrid(g, g)
        x, y, r = undistort(np.array(c["p"]), (X.ravel() - cx) / c["fx"], (Y.ravel() - c["cy"]) / c["fy"], 60)
        _TAB[k] = np.stack([x, y, r], 1).reshape(len(g), len(g), 3)
    return _TAB[k]

def rays_genau(cam, px, flip_cx):
    c = cal[str(cam)]; cx = (1016 - c["cx"]) if (flip_cx and cam == 1) else c["cx"]
    xt = (px[:, 0] - cx) / c["fx"]; yt = (px[:, 1] - c["cy"]) / c["fy"]
    return undistort(np.array(c["p"]), xt, yt)

def rays(cam, px, flip_cx):
    px = np.asarray(px, float)
    if LOCH:
        f, cx, cy, _ = LOCH; d = np.stack([(px[:, 0] - cx) / f, -(px[:, 1] - cy) / f, -np.ones(len(px))], 1)
        d /= np.linalg.norm(d, axis=1, keepdims=True); return (T[cam][:, :3] @ d.T).T, T[cam][:, 3], np.zeros(len(px))
    tab = _tabelle(cam, flip_cx); n = len(tab)
    u = (px + 64) / TAB_N; innen = np.isfinite(u).all(1) & (u >= 0).all(1) & (u < n - 1).all(1)
    i = np.where(innen[:, None], u, 0).astype(int); f = np.where(innen[:, None], u - i, 0); fx, fy = f[:, :1], f[:, 1:]
    ix, iy = i[:, 0], i[:, 1]; ecken = np.stack([tab[iy, ix], tab[iy, ix + 1], tab[iy + 1, ix], tab[iy + 1, ix + 1]])
    w = (1 - fy) * ((1 - fx) * ecken[0] + fx * ecken[1]) + fy * ((1 - fx) * ecken[2] + fx * ecken[3])
    schlecht = ~innen | (ecken[:, :, 2] > 1e-6).any(0)            # ausserhalb oder nicht konvergiert: genau rechnen
    x, y, res = w[:, 0].copy(), w[:, 1].copy(), w[:, 2].copy()
    if schlecht.any(): x[schlecht], y[schlecht], res[schlecht] = rays_genau(cam, px[schlecht], flip_cx)
    d = np.stack([x, -y, -np.ones_like(x)], 1)          # OpenVR: y nach oben, -z nach vorn
    d /= np.linalg.norm(d, axis=1, keepdims=True)
    return (T[cam][:, :3] @ d.T).T, T[cam][:, 3], res

def projiziere(cam, P):
    """Kopfraum (n,3) -> Fischaugen-Pixel (n,2) dieses Auges (Gegenstueck zu rays)."""
    if LOCH:
        f, cx, cy, _ = LOCH; X = (np.asarray(P) - T[cam][:, 3]) @ T[cam][:, :3]
        with np.errstate(divide="ignore", invalid="ignore"): return np.stack([cx + f * X[:, 0] / -X[:, 2], cy + f * X[:, 1] / X[:, 2]], 1)
    c = cal[str(cam)]; X = (np.asarray(P) - T[cam][:, 3]) @ T[cam][:, :3]
    x, y = distort(np.array(c["p"]), X[:, 0] / -X[:, 2], X[:, 1] / X[:, 2]); return np.stack([x * c["fx"] + c["cx"], y * c["fy"] + c["cy"]], 1)

def tri(o0, d0, o1, d1):
    """Naechste Punkte je Strahlenpaar (Einheitsrichtungen), alle Punkte auf einmal."""
    w = np.asarray(o1, float) - o0; c = np.einsum("ij,ij->i", d0, d1); a0 = d0 @ w; a1 = d1 @ w
    n = np.maximum(1 - c * c, 1e-12); s0 = (a0 - c * a1) / n; s1 = (c * a0 - a1) / n
    p0 = o0 + s0[:, None] * d0; p1 = o1 + s1[:, None] * d1
    return (p0 + p1) / 2, np.linalg.norm(p0 - p1, axis=1), (s0 > 0) & (s1 > 0)

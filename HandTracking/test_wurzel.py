"""Prueft die Skelett-Konvention aus driver.cpp: gemeldete Pose * Skelett = Handlage des Retargeters, Wurzel = Identitaet, Finger nach -Z."""
import re, numpy as np
from retarget import Retargeter, q2m, m2q, fk
src = open("treiber/psvr2hands/src/driver.cpp", encoding="utf-8").read()
def tab(n, k):
    z = re.search(n + r"\[2\]\[\d\] = (\{\{.*?\}\});", src).group(1); return np.array([float(x) for x in re.findall(r"-?\d+\.\d+", z)]).reshape(2, k)
T, Q = tab("IDX_T", 3), tab("IDX_Q", 4); Y = np.diag([-1.0, 1.0, -1.0]); rng = np.random.default_rng(0)
for s, seite in enumerate(("left", "right")):
    r = Retargeter(seite); W = q2m(Q[s] / np.linalg.norm(Q[s])); H = q2m(m2q(np.linalg.qr(rng.normal(size=(3, 3)))[0] * 1.0)); U, _, V = np.linalg.svd(H); H = U @ V
    if np.linalg.det(H) < 0: H = -H
    Rr = H @ Y @ W.T; pr = -Rr @ T[s]                                # gemeldete Pose (Hand im Ursprung)
    q = r.q.copy(); t = r.t.copy(); q[0] = (0, 0, 0, 1); q[1] = m2q(W @ q2m(r.q[1])); t[1] = T[s] + W @ r.t[1]
    P, _ = fk(r.par, t, q); soll = r.Pr @ H.T; d = np.linalg.norm(P @ Rr.T + pr - soll, axis=1)[1:26].max()
    f = P[12] - P[1]; f /= np.linalg.norm(f); print(seite, f"groesste Abweichung {d*1000:.4f} mm, Fingerrichtung in /pose/raw {np.round(f, 2)}")
    assert d < 1e-5 and f[2] < -0.5, "Skelett-Konvention verletzt"
print("OK")

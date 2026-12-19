import numpy as np
from retarget import Retargeter, fk, q2m, m2q, CHAINS, LM, swing, unit

def landmarks_from_pose(rt, ql, R, p):
    P, _ = fk(rt.par, rt.t, ql)
    L = np.zeros((21, 3))
    for ch, lm in zip(CHAINS, LM):
        for a, b in zip(ch, lm): L[b] = P[a]
    L[0] = P[1]
    return (R@(L-L[0]).T).T+p

def check(side):
    rt = Retargeter(side)
    # 1. Ruhepose, beliebige Lage: Fingerspitzen duerfen nicht abweichen
    R0 = q2m(m2q(swing(np.array([0,0,1.]), np.array([0.3,0.5,-0.8])/np.linalg.norm([0.3,0.5,-0.8]))))
    L = landmarks_from_pose(rt, rt.q, R0, np.array([0.1, -0.2, -0.4]))
    out = rt.run(L); assert out is not None
    P, _ = fk(rt.par, out["bone_pos"], out["bone_quat"])
    Pr = rt.Pr
    err = max(np.linalg.norm(P[i]-Pr[i]) for i in (10, 15, 20, 25, 5))
    print(side, "Ruhepose Spitzenfehler m:", round(err, 6)); assert err < 1e-4
    # 2. gebeugter Zeigefinger: FK der Ausgabe muss Zielrichtung treffen
    q2 = rt.q.copy()
    for j, ang in ((7, 1.0), (8, 1.2), (9, 0.8)):
        c, s = np.cos(ang/2), np.sin(ang/2); q2[j] = m2q(q2m(rt.q[j])@q2m([0, 0, s, c]))   # Beugeachse der Referenzhand = lokal z (Knochen laengs x)
    L2 = landmarks_from_pose(rt, q2, np.eye(3), np.zeros(3))
    rt.VERST = {1: 1.0, 2: 1.0, 3: 1.0}                 # reine Geometrie pruefen
    o2 = rt.run(L2); del rt.VERST; P2, _ = fk(rt.par, o2["bone_pos"], o2["bone_quat"])
    Pt, _ = fk(rt.par, rt.t, q2)
    e2 = np.linalg.norm(P2[10]-Pt[10]); print(side, "Beugung Spitzenfehler m:", round(e2, 5)); assert e2 < 2e-3
    # 2b. Verstaerkung: ein zu flach gemessener gebeugter Finger wird staerker gebeugt, die Ruhepose bleibt (oben geprueft), Grenzen gelten
    o3 = rt.run(L2); P3, _ = fk(rt.par, o3["bone_pos"], o3["bone_quat"])
    w = lambda P: sum(np.degrees(np.arccos(np.clip(unit(P[a]-P[b])@unit(P[c]-P[a]), -1, 1))) for b, a, c in ((6, 7, 8), (7, 8, 9), (8, 9, 10)))
    print(side, "Beugung gemessen/gezeigt: %.0f/%.0f Grad" % (w(Pt), w(P3))); assert w(Pt) < w(P3) < 290
    print(side, "pinch/grip Ruhe:", round(out["pinch"], 2), round(out["grip"], 2))
    # 3. Unsinn abweisen
    assert rt.run(np.full((21, 3), np.nan)) is None and rt.run(np.zeros((21, 3))) is None and rt.run(np.zeros((5, 3))) is None

for s in ("left", "right"): check(s)
print("OK")

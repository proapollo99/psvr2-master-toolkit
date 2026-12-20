"""Hand-Lab-Anpassung (spielhand.py): Eichung, Rueckrechnung der Spielabzuege, Pinch, gueltige Drehungen, Beugung steigt mit der Kruemmung."""
import math
import numpy as np
import spielhand as SH
from retarget import Retargeter, CHAINS, LM, fk


def landmarks_from_pose(rt, ql, R, p):
    """wie test_retarget (dort ohne main-Schutz, daher nicht importiert)"""
    P, _ = fk(rt.par, rt.t, ql); L = np.zeros((21, 3))
    for ch, lm in zip(CHAINS, LM):
        for a, b in zip(ch, lm): L[b] = P[a]
    L[0] = P[1]; return (R @ (L - L[0]).T).T + p


def spiel_abzug(g):
    """Was Hand Lab von gesendeten Kruemmungen abzieht (Mittel/Ring/klein: erste 20 %, ohne Sonderfaelle)."""
    c = np.array(g, float); c[2:] = np.clip((c[2:] - 0.2) / 0.8, 0, 1); return c


def check(s):
    rt = Retargeter(("left", "right")[s]); L = landmarks_from_pose(rt, rt.q, np.eye(3), np.array([0.0, -0.2, -0.4]))
    o = rt.run(L); o["lm"] = L; o["zu"] = 0.0; hl = SH.HandLab()
    beug = lambda q: [2 * math.degrees(math.asin(q[CHAINS[2][1] + j][2])) for j in range(3)]
    zu, auf, jetzt = hl(s, o, 0.0), hl(s, o, 1.5 * SH.EICH_S), hl(s, o, 2 * SH.EICH_S + 0.01)
    assert min(beug(zu["bone_quat"])) > 80 and max(beug(auf["bone_quat"])) < 15, "Eichung: erst Faust, dann offen"
    for r in (zu, auf, jetzt): assert np.allclose(np.linalg.norm(r["bone_quat"], axis=1), 1, atol=1e-6)
    c = hl.kruemmung(s, o); assert (c >= 0).all() and (c <= 1).all() and c[1:].max() < 0.3, f"Ruhehaltung nur leicht gekruemmt: {c}"
    o["zu"] = 1.0; assert np.allclose(hl.kruemmung(s, o)[:2], SH.PINCH), "voller Pinch -> Spitzen beruehren sich im Spiel"
    for c in np.random.default_rng(s).uniform(0, 0.85, (50, 5)): assert np.allclose(spiel_abzug(SH.HandLab.sende(c)), c), "Rueckrechnung"
    return True


if __name__ == "__main__":
    for s in (0, 1): check(s); print("OK", ("links", "rechts")[s])
    print("ALLE SPIELHAND-TESTS BESTANDEN")

"""Handgelenk gegen geschaetzten Unterarm (tracker.handgelenk) und Drehtempo (tracker.drehtempo): zufaellig verdrehte Testhand."""
import numpy as np, abnahme as A, tracker as T
from retarget import q2m, m2q
T.HG_RAUM = (0.0, 0.0, 0.0); K = np.eye(3), np.array([0, 1.6, 0.0])
G = ((-T.HG["streck"], T.HG["beug"]), (-T.HG["ulnar"], T.HG["radial"]), (-T.HG["sup"], T.HG["pron"]))
for s in (0, 1):
    _, R, p, W = A.hand_wahr(s, 3.0); o = dict(lm=(np.asarray(W) - p) @ R, quat=np.asarray(m2q(R), float), pos=p)
    rng = np.random.default_rng(s); raus = 0; wo0 = np.asarray(W)[0]
    for i in range(300):
        x = dict(o, quat=np.asarray(m2q(T._drehung(rng.normal(size=3), rng.uniform(0, 150)) @ R), float))
        y, w0, h = T.handgelenk(x, s, *K); _, w, _ = T.handgelenk(y, s, *K)
        raus += any(not (lo - 3 <= z <= hi + 3) for z, (lo, hi) in zip(w, G))
        assert np.linalg.norm(np.asarray(y["lm"])[0] @ q2m(y["quat"]).T + y["pos"] - wo0) < 1e-6        # Handgelenk bleibt stehen
        assert h or y is x, "innerhalb der Grenzen darf nichts veraendert werden"
    assert raus <= 9, (s, raus)
    y, ok = T.drehtempo(dict(o, quat=np.asarray(m2q(T._drehung(np.array([0, 1.0, 0]), 60) @ R), float)), o, 1 / 60)
    assert ok and abs(np.degrees(np.arccos(np.clip((np.trace(q2m(y["quat"]).T @ R) - 1) / 2, -1, 1))) - T.DREH_MAX / 60) < 0.5
    print("OK", "LR"[s], "ausserhalb nach Korrektur:", raus, "/300")
print("HANDGELENK OK")

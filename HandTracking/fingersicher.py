"""Sicherer Fingermodus (Test 2026-12-24: "Safe-Variante ... wie am Controller: Daumen, Zeigefinger separat, die 3 Finger zusammen").
Statt jedes Gelenk aus den Messpunkten zu stellen, gibt es nur 3 Kanaele mit je einem Beugewert 0..1: Daumen, Zeigefinger und
Mittel+Ring+kleiner Finger (Median). Jeder Kanal ist ein Schalter offen/zu mit Hysterese und
Entprellung; die Anzeige gleitet zwischen festen, anatomisch sauberen Posen (offen / Faust aus handposen.beuge). Bei fehlender
Messung bleibt der Zustand LOS_S Sekunden, dann geht die Hand auf. Pinch und Griff sind Schalter mit Hysterese
und Mindesthaltezeit (kein ungewolltes Loslassen). Handlage bleibt wie im vollen Modus."""
import numpy as np
import handposen
from retarget import Retargeter, CHAINS, LM, beugung, fk, q2m, m2q

STUFEN_N = 41                                   # Tabellenstufen je Beugewert
FINGER_B = (35.0, 150.0)                        # Grad Beugungssumme: offen / zu (Faust misst 130-200, offene Hand < 40)
SPITZE = (1.95, 1.0)            # Median |Spitze-Handgelenk|/palm der 3er-Gruppe: offen ~1.95, Faust ~1.0. Hochkant offen misst die
                                # Beugung oft falsch hoch (092853 hochkant_gegen P95 1.04), der Spitzenabstand nicht (P5 1.38)
DAUMEN_D = (1.15, 0.7)                          # Abstand Daumenspitze - Zeigefinger-Mittelgelenk / Handflaeche: abgespreizt / angelegt
ZU, ZU_N = (0.75, 0.30), 6                      # Beugewert: zu ab / offen unter; Bilder in Folge bis zum Wechsel (092853: Formwechsel 571 -> 523)
GLEIT = 0.25                                    # Anzeige gleitet je Bild um so viel zum neuen Zustand (~4 Bilder)
PINCH = (0.85, 0.66)
PINCH_TOR = (0.3, 1.0, 0.65)
PINCH_LOS_D3, PINCH_N = 1.0, 3  # gehalten nur bis 3D-Abstand > 1.0 palm (echt P95 0.8); Beginn erst nach PINCH_N Bildern in Folge mit offenem Tor
                                # Pinch-Beginn nur mit Zeige-Beugung 0.3..1.0 und 3D |Daumen-Zeige|/palm <= 0.65: Test 2026-12-25 hochkant offen
                                # 72 % Fehlpinch (Zeige P50 0.23, Abstand P50 0.77), Faust 20 % (Zeige 1.17); echte Pinches Zeige P5 0.31, Abstand P95 0.79                            # Tracker-Pinch an / aus (dort schon Bild-Hysterese)
HALTE_S = 0.15                                  # Schalter frueheste Aenderung nach dem letzten Wechsel
LOS_S = 1.0                                     # so lange ohne Messung bleiben Pinch/Griff gehalten, dann gehen sie auf


def _rt(side):
    rt = Retargeter(side); rt.einzeln_verstaerken = lambda Q, ql: None; rt.faust_halten = lambda Q, ql: None   # nur reine Pose
    return rt


KUPPE_R, KUPPE_S = 0.007, 0.65   # Kuppe = Endglied bei 65 % + 7 mm zur Beugeseite (halbe Fingerdicke)


def _beugeseite(rt, side, j, k, f):
    """Beugeseite (palmar) des Endglieds j->k im Knochenraum: Tempo der Spitze a x d beim Beugen des Endgelenks von Finger f."""
    w0 = [[0.3, 0.3, 0.3] for _ in range(5)]; w1 = [list(x) for x in w0]; w1[f][2] += 0.3
    q0, q1 = (rt.run(L, rt.pose(L))["bone_quat"] for L in (handposen.beuge(side, w0), handposen.beuge(side, w1)))
    D = q2m(q0[j]).T @ q2m(q1[j]); a = np.array([D[2, 1] - D[1, 2], D[0, 2] - D[2, 0], D[1, 0] - D[0, 1]])
    p = np.cross(a, rt.t[k]); return p / np.linalg.norm(p)


def kuppen(rt, ql, nl):
    """Kuppenpunkte und Beugeseiten (Welt) von Daumen- (4->5) und Zeigefinger-Endglied (9->10)."""
    P, R = fk(rt.par, rt.t, ql)
    return [(P[j] + KUPPE_S * (P[k] - P[j]) + KUPPE_R * (R[j] @ n), R[j] @ n) for (j, k), n in zip(((4, 5), (9, 10)), nl)]


def kuppen_schliessen(rt, side, ql):
    """Pinch-Pose so drehen, dass sich Daumen- und Zeigekuppe beruehren und gegenueberliegen (Headset-Test 2026-12-25: "Daumen und
    Zeigefinger liegen nicht genau aufeinander"; vorher Kuppen 11,7 mm auseinander, Ausrichtung cos +0,31 statt gegenueber)."""
    from scipy.optimize import minimize
    nl = [_beugeseite(rt, side, 4, 5, 0), _beugeseite(rt, side, 9, 10, 1)]; J = (2, 3, 4, 7, 8, 9)
    def setze(x):
        q = ql.copy()
        for i, j in enumerate(J): q[j] = m2q(q2m(ql[j]) @ _rotv(x[3 * i:3 * i + 3]))
        return q
    def kosten(x):
        (a, na), (b, nb) = kuppen(rt, setze(x), nl)
        return (np.linalg.norm(a - b) / 0.001) ** 2 + 50 * (1 + na @ nb) + 20 * float(x @ x)
    x = minimize(kosten, np.zeros(3 * len(J)), method="L-BFGS-B").x
    return setze(x), nl


def _rotv(v):
    th = float(np.linalg.norm(v))
    if th < 1e-12: return np.eye(3)
    k = v / th; K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]]); return np.eye(3) + np.sin(th) * K + (1 - np.cos(th)) * K @ K


class FingerSicher:
    def __init__(self, side):
        self.side = side; rt = _rt(side); self.q0 = rt.q.copy()
        zu_d, zu_f = handposen.DAUMEN[1], handposen.FINGER_STUFE[2]
        self.tab = []
        for c in np.linspace(0, 1, STUFEN_N):
            L = handposen.beuge(side, [tuple(c * a for a in zu_d)] + [tuple(c * a for a in zu_f)] * 4)
            self.tab.append(rt.run(L, rt.pose(L))["bone_quat"].copy())
        L = handposen.pinch_pose(side); self.pinch_alt = rt.beruehre(rt.run(L, rt.pose(L))["bone_quat"], 1.0)
        self.pinch_q, self.kuppe_n = kuppen_schliessen(rt, side, self.pinch_alt); self.rt = rt; self.kuppen_an = False   # Schalter "grenzen"
        self.c = [0.0, 0.0, 0.0]; self.z = [False, False, False]; self.n = [0, 0, 0]; self.z_anz = [False, False, False]; self.griff = self.pinch = False; self.n_p = 0; self.t_g = self.t_p = self.t_m = -1e9

    @staticmethod
    def messe(Q):
        Q = np.asarray(Q); palm = max(float(np.linalg.norm(Q[9] - Q[0])), 1e-6)
        d = float(np.linalg.norm(Q[4] - Q[6])) / palm
        b = [beugung(Q, LM[f]) for f in (1, 2, 3, 4)]
        sp = float(np.median([np.linalg.norm(Q[i] - Q[0]) for i in (12, 16, 20)])) / palm
        return [(DAUMEN_D[0] - d) / (DAUMEN_D[0] - DAUMEN_D[1]), (b[0] - FINGER_B[0]) / (FINGER_B[1] - FINGER_B[0]),
                min((float(np.median(b[1:])) - FINGER_B[0]) / (FINGER_B[1] - FINGER_B[0]), (SPITZE[0] - sp) / (SPITZE[0] - SPITZE[1]))]

    def update(self, o, frisch, now):
        """o = Tracker-Ausgabe (mit lm, pinch) oder None. -> o mit sicheren bone_quat/pinch/grip und Handform-Kennzahl 'var'."""
        if o is None: return None
        if frisch and o.get("lm") is not None:
            self.t_m = now
            for k, x in enumerate(self.messe(o["lm"])):   # je Kanal Schalter offen/zu: Hysterese + ZU_N Bilder in Folge
                w = (x >= ZU[0]) if not self.z[k] else (x > ZU[1])
                self.n[k] = self.n[k] + 1 if w != self.z[k] else 0
                if self.n[k] >= ZU_N: self.z[k], self.n[k] = w, 0
            Q = np.asarray(o["lm"]); zg = self.messe(Q)[1]; d3 = float(np.linalg.norm(Q[4] - Q[8])) / max(float(np.linalg.norm(Q[9] - Q[0])), 1e-6)
            tor = PINCH_TOR[0] <= zg <= PINCH_TOR[1] and d3 <= PINCH_TOR[2]
            self.n_p = self.n_p + 1 if o["pinch"] >= PINCH[0] and tor else 0
            p = self.n_p >= PINCH_N or (self.pinch and o["pinch"] > PINCH[1] and d3 <= PINCH_LOS_D3)
            if p != self.pinch and now - self.t_p >= HALTE_S: self.pinch, self.t_p = p, now
        elif now - self.t_m > LOS_S: self.z = [False, False, False]; self.pinch = False
        self.griff = self.z[2]
        # Daumen nur bei geschlossener 3er-Gruppe angelegt (wie am Controller auf den Tasten): allein gemessen flatterte er
        # (Mitschnitte 121008/092853: 212/243 Wechsel in 5/4 min, mehr als alle anderen Kanaele zusammen). Daumen hoch in der Faust geht.
        self.z_anz = [self.z[0] and self.z[2], self.z[1], self.z[2]]
        for k in range(3): self.c[k] = float(np.clip(self.c[k] + np.sign(self.z_anz[k] - self.c[k]) * GLEIT, 0, 1)) if abs(self.z_anz[k] - self.c[k]) > GLEIT else float(self.z_anz[k])
        ql = self.q0.copy(); idx = [int(round(c * (STUFEN_N - 1))) for c in self.c]
        for f, k in ((0, 0), (1, 1), (2, 2), (3, 2), (4, 2)): ql[CHAINS[f]] = self.tab[idx[k]][CHAINS[f]]
        if self.pinch:
            for f in (0, 1): ql[CHAINS[f]] = (self.pinch_q if self.kuppen_an else self.pinch_alt)[CHAINS[f]]
        st = [int(self.z_anz[0]), 2 * int(self.z_anz[1]), 2 * int(self.z_anz[2])]
        var = handposen.STUFEN.index((st[0], st[1], st[2], st[2]))
        if self.pinch: var = handposen.PINCH_ZU if st[2] == 2 else handposen.PINCH
        return dict(o, bone_quat=ql, pinch=1.0 if self.pinch else 0.0, grip=1.0 if self.griff else 0.0, var=var)


if __name__ == "__main__":   # Selbsttest: synthetische offene Hand, Faust, Pinch; Halten ohne Messung; kein Flattern bei Rauschen
    for side in ("left", "right"):
        fs = FingerSicher(side); rt = _rt(side); t = 0.0
        (ka, na), (kb, nb) = kuppen(fs.rt, fs.pinch_q, fs.kuppe_n)
        assert np.linalg.norm(ka - kb) < 0.002 and na @ nb < -0.8, ("Pinch: Kuppen beruehren sich nicht", side, np.linalg.norm(ka - kb), na @ nb)
        def o_von(L, pinch=0.0):
            r = rt.run(L, rt.pose(L)); return dict(r, lm=r["lm"], pinch=pinch)
        offen = o_von(handposen.rest_lm(side)); faust = o_von(handposen.beuge(side, handposen.kombi_winkel(1, 2, 2, 2)))
        for _ in range(20): t += 0.02; a = fs.update(faust, True, t)
        assert fs.z[1:] == [True, True] and fs.c[1:] == [1.0, 1.0] and a["grip"] == 1.0 and a["var"] in (handposen.STUFEN.index((0, 2, 2, 2)), handposen.STUFEN.index((1, 2, 2, 2))), (side, fs.c, a["var"])
        for _ in range(10): t += 0.02; a = fs.update(faust, False, t)
        assert a["grip"] == 1.0, "ohne Messung halten"
        t += 1.1; assert fs.update(faust, False, t)["grip"] == 0.0, "nach LOS_S ohne Messung loslassen"
        for _ in range(20): t += 0.02; a = fs.update(faust, True, t)
        for _ in range(30): t += 0.02; a = fs.update(offen, True, t)
        assert fs.c[1:] == [0.0, 0.0] and a["grip"] == 0.0 and a["pinch"] == 0.0, (side, fs.c)
        rng = np.random.default_rng(1); wechsel = 0; alt = a["var"]
        for _ in range(200):
            t += 0.02; o = dict(offen, lm=offen["lm"] + rng.normal(0, 0.002, (21, 3))); a = fs.update(o, True, t); wechsel += a["var"] != alt; alt = a["var"]
        assert wechsel == 0, f"Flattern {wechsel}"
        for _ in range(10): t += 0.02; a = fs.update(dict(offen, pinch=0.95), True, t)
        assert a["pinch"] == 0.0, "Pinch bei offener Hand (Bildabstand taeuscht, Tor muss sperren)"
        pz = o_von(handposen.pinch_pose(side))
        for k in range(20): t += 0.02; a = fs.update(dict(pz, pinch=0.9 if k % 4 else 0.7), True, t)
        assert a["pinch"] == 1.0, ("Pinch losgelassen trotz Hysterese", fs.messe(pz["lm"]))
        assert np.isfinite(a["bone_quat"]).all() and np.allclose(np.linalg.norm(a["bone_quat"], axis=1), 1, atol=1e-6)
    print("fingersicher: OK")

"""Handposen der Referenzhand (21 MediaPipe-Punkte im Ruheraum) und Handform-Varianten fuer die Rendermodelle.
Gemeinsam genutzt von abnahme.py (synthetische Wahrheit), handmodell.py (Modelle je Variante) und dienst.py (Variantenwahl)."""
import numpy as np
from retarget import Retargeter, CHAINS, LM, frame, beugung

_REF = {}
def ref(side):
    if side not in _REF: _REF[side] = Retargeter(side)
    return _REF[side]

def rest_lm(side):
    rt = ref(side); L = np.zeros((21, 3))
    for ch, lm in zip(CHAINS, LM):
        for a, b in zip(ch, lm): L[b] = rt.Pr[a]
    L[0] = rt.Pr[1]; return L

def drehe(v, ax, ang):
    ax = ax / np.linalg.norm(ax); c, s = np.cos(ang), np.sin(ang)
    return v * c + np.cross(ax, v) * s + ax * (ax @ v.T).T[..., None] * (1 - c) if v.ndim == 2 else v * c + np.cross(ax, v) * s + ax * (ax @ v) * (1 - c)

def beuge(side, winkel):
    """winkel[f] = (a1, a2, a3) Beugung in rad je Finger (0 Daumen .. 4 kleiner Finger), Gelenke an LM[f][1..3]. -> 21 Punkte im Ruheraum."""
    L = rest_lm(side).copy(); F = frame(L[0], L[5], L[9], L[17]); n = F[:, 2] * (1 if side == "right" else -1)
    for f, lm in enumerate(LM):
        kette = lm if f == 0 else lm[1:]          # Daumen: 1,2,3,4 ; Finger: MCP, PIP, DIP, Spitze
        # feste Scharnierachse je Finger (aus der Ruhelage): vorher je Gelenk neu aus der schon gebeugten Richtung berechnet ->
        # ab ~90 Grad Grundgelenk kippte die Achse und Mittel-/Endglied bogen sich nach HINTEN (Faust "gebrochen", 2026-12-13)
        ax_f = np.cross(L[kette[1]] - L[kette[0]], n)
        for k in range(3):
            j = kette[k]; ax = ax_f
            if np.linalg.norm(ax) < 1e-9: continue
            idx = kette[k + 1:]
            L[idx] = L[j] + np.array([drehe(p, ax, winkel[f][k]) for p in L[idx] - L[j]])
    return L

def pinch_pose(side, winkel=None, abstand=0.012):
    w = winkel or [(0.3, 0.2, 0.2), (0.5, 0.6, 0.3), (0.3, 0.3, 0.2), (0.3, 0.3, 0.2), (0.3, 0.3, 0.2)]
    L = beuge(side, w); a = L[1]; v = L[4] - a; z = L[8] - a
    z = z - abstand * (z / np.linalg.norm(z))       # Daumenspitze vor die Zeigefingerspitze
    u, w2 = v / np.linalg.norm(v), z / np.linalg.norm(z); k = np.cross(u, w2); c = u @ w2
    K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]]); M = np.eye(3) + K + K @ K / (1 + c)
    L[1:5] = a + (L[1:5] - a) @ M.T; L[1:5] = a + (L[1:5] - a) * (np.linalg.norm(z) / np.linalg.norm(L[4] - a)); return L

# Handform-Varianten der Rendermodelle (Reihenfolge = Kennzahl im Feed, hflags Bit 16-23; 0 = Standard).
# Live-Test 3 (2026-12-13): "jeden Finger einzeln bewegen", "Faust: Daumen steht ab", "Pinch geht nicht". SteamVR-Rendermodelle sind
# starr -> je Fingerstellung ein Modell: Daumen 2 Stufen (abgespreizt / angelegt) x Zeige-, Mittelfinger, Ring+kleiner Finger je 3 Stufen
# (offen / halb / zu) = 54 Kombinationen, dazu 2 Pinch-Formen (Daumen beruehrt Zeigefinger; uebrige offen bzw. eingerollt).
# Ring- und kleiner Finger teilen sich die Beugesehnen (Musculus flexor digitorum profundus) und werden zusammen gestuft.
DAUMEN = [(0.0, 0.0, 0.0), (0.9, 0.7, 0.6)]                       # abgespreizt / in die Faust angelegt (Vorschau 2026-12-13)
FINGER_STUFE = [(0.0, 0.0, 0.0), (0.7, 0.8, 0.5), (1.3, 1.5, 1.0)]   # offen / halb / zu
SONDER = {(0, 0, 0, 0): "offen", (1, 2, 2, 2): "faust", (1, 0, 2, 2): "zeigen", (0, 1, 1, 1): "greifen"}
def kombi_winkel(d, i, m, r): return [DAUMEN[d], FINGER_STUFE[i], FINGER_STUFE[m], FINGER_STUFE[r], FINGER_STUFE[r]]
STUFEN = [(d, i, m, r) for d in range(2) for i in range(3) for m in range(3) for r in range(3)]
VARIANTEN = [(SONDER.get(s, "k%d%d%d%d" % s), (lambda w: (lambda side: beuge(side, w)))(kombi_winkel(*s))) for s in STUFEN]
VARIANTEN += [("pinch", lambda s: pinch_pose(s, abstand=0.006)),
              ("pinch_zu", lambda s: pinch_pose(s, [(0.3, 0.2, 0.2), (0.5, 0.6, 0.3)] + [FINGER_STUFE[2]] * 3, abstand=0.006))]
assert len(VARIANTEN) <= 64                                       # Treiber: kVarianten
VORSCHAU = ["offen", "faust", "zeigen", "greifen", "k0222", "k1000", "k1110", "pinch", "pinch_zu"]
GREIFEN = [n for n, _ in VARIANTEN].index("greifen")
PINCH = [n for n, _ in VARIANTEN].index("pinch"); PINCH_ZU = PINCH + 1
# Darstellung im Rendermodell, wo sie von der Merkmals-Pose abweicht: die Referenzhand ist in Ruhe leicht gekruemmt (kleiner Finger ~40 Grad),
# "offen" wirkte live dadurch mit verbogenem kleinen Finger -> Finger fuer das Modell gestreckt (Merkmale/Wahl unveraendert).
DARSTELLUNG = {}   # seit cc0hand die eigene Netzform als Ruhe nimmt (2026-12-13), ist "offen" = Netz wie modelliert (gerade Finger)
def darstellung(k, seite):
    name, fn = VARIANTEN[k]; return DARSTELLUNG.get(name, fn)(seite)

def merkmale(Q):
    """21 Punkte (Ruheraum) -> Merkmale: Beugung je Finger (Grad/100) und Pinch-Abstand (normiert, x3)."""
    palm = max(float(np.linalg.norm(Q[9] - Q[0])), 0.04)
    return np.array([beugung(Q, LM[f]) / 100.0 for f in range(5)] + [3.0 * float(np.linalg.norm(Q[4] - Q[8])) / palm])

GEWICHT = np.array([1.0, 1.0, 1.0, 1.0, 1.0, 0.3])
_VM = {}
def varianten_merkmale(side):
    if side not in _VM: _VM[side] = np.array([merkmale(f(side)) for _, f in VARIANTEN])
    return _VM[side]

class Formwahl:
    """Waehlt die Handform je Finger: Beugung jedes Fingers (bzw. Ring+klein gemittelt) auf die naechste Stufe, mit Hysterese
    (Stufenwechsel erst, wenn die neue Stufe um 30 % des Stufenabstands naeher liegt, und 2 Bilder in Folge). Pinch: Daumen- und Zeigefingerspitze nah."""
    def __init__(self, side):
        self.side, self.k, self.kand, self.n = side, 0, 0, 0; self.st = [0, 0, 0, 0]
        vm = varianten_merkmale(side); self.stufe_m = []
        for f, anz in enumerate((2, 3, 3, 3)):                     # Merkmalswert je Stufe (aus den Modell-Posen selbst)
            werte = []
            for s in range(anz):
                k = next(j for j, st in enumerate(STUFEN) if st[f] == s and all(st[g] == 0 for g in range(4) if g != f))
                werte.append(vm[k][f] if f < 3 else (vm[k][3] + vm[k][4]) / 2)
            self.stufe_m.append(np.array(werte))
    def _stufe(self, f, x):
        w = self.stufe_m[f]; s = self.st[f]
        best = int(np.argmin(np.abs(w - x)))
        if best != s and abs(x - w[s]) - abs(x - w[best]) < 0.45 * abs(w[best] - w[s]): best = s   # Hysterese (Live-Test 4: gedrehte Faust oeffnete sich kurz)
        return best
    def update(self, Q, p2d=None):
        if Q is None: return self.k
        m = merkmale(np.asarray(Q))
        if p2d is not None and m[5] < 1.8: m[5] = min(m[5], p2d)        # Bildabstand (Tracker.pinch_2d), 3D nur als Plausibilitaet
        x = [m[0], m[1], m[2], (m[3] + m[4]) / 2]
        neu = [self._stufe(f, x[f]) for f in range(4)]
        k = STUFEN.index(tuple(neu))
        if m[5] < 0.45 and neu[1] < 2: k = PINCH_ZU if neu[2] == 2 and neu[3] == 2 else PINCH   # Daumen an Zeigefinger
        if k != self.k:
            self.n = self.n + 1 if k == self.kand else 1; self.kand = k
            if self.n >= 3: self.k, self.n = k, 0; self.st = list(STUFEN[k]) if k < len(STUFEN) else neu
        else: self.n = 0
        return self.k

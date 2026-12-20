"""Anpassung an Spiele, die unser Skelett nicht 1:1 anzeigen. Bisher nur Aperture Hand Lab (Headset-Test 2026-12-20: "muss die Finger zu
weit beugen", "Daumen und Zeigefinger naehern sich, verbinden sich aber nicht").
Hand Lab rechnet aus unseren Knochendrehungen je Finger EINEN Kruemmungswert 0..1 (zwischen einer offenen und einer geschlossenen
Index-Haltung, bezogen auf den bisher kleinsten/groessten Wert) und blendet damit seine Roboterhand von offen nach geschlossen. Bei
Mittel-, Ring- und kleinem Finger gehen die ersten 20 % verloren. Beim echten Pinch blieben so 4-6 cm offen: die Roboterfinger treffen sich
nur bei Daumen 0,85 / Zeigefinger 0,75. Darum hier rueckwaerts: gewuenschte Kruemmung -> Drehungen, aus denen das Spiel genau sie errechnet.
Einzelne Gelenke und Spreizen kann Hand Lab nicht zeigen. Nachgerechnet und gegen die VR-Bilder des Tests geprueft."""
import math
import numpy as np
from retarget import CHAINS, LM, Retargeter, beugung, fk

HAND_LAB = "steam.app.868020"
# Beugung (Grad) je Gelenk von Zeige- bis kleinem Finger in den beiden Bezugshaltungen des Spiels
OFFEN = np.array([[10.1, -5.3, -1.5], [9.9, 6.9, -7.6], [9.0, 3.4, 4.6], [8.8, 12.2, -8.4]])
ZU = np.array([[90.0, 105.4, 80.1], [93.1, 99.0, 97.4], [91.1, 96.6, 102.4], [88.3, 90.7, 94.8]])
# Daumen: Drehungen (x,y,z,w) der drei Gelenke, rechte Hand, OpenVR
DAUMEN = np.array([[[-.4641, .6234, -.2721, .5674], [.0829, .0195, .0551, .9948], [-.0032, .0219, -.2220, .9748]],
                   [[-.2347, .8387, -.1204, .4765], [-.0142, -.0819, .3974, .9139], [.0199, .0001, .5509, .8343]]])
# Weg der Daumenspitze der Roboterhand bei Kruemmung 0, 1/4 .. 1 (m, Ruheraum der rechten Hand)
DAUMENWEG = np.array([[-.0306, .1136, -.0831], [-.0496, .0897, -.0981], [-.0648, .0591, -.0993], [-.0707, .0294, -.0877], [-.0662, .0080, -.0689]])
PINCH = (0.85, 0.75)                        # Kruemmung Daumen / Zeigefinger, bei der sich die Spitzen der Roboterhand beruehren (12,7 mm = Fingerdicke)
BEUGUNG, KRUEMMUNG = (18.0, 60.0, 165.0), (0.0, 0.24, 1.0)     # gemessene Fingerbeugung -> Kruemmung: kleine Beugung 1:1, Faust ganz zu (verdeckte Finger werden zu flach gemessen)
EICH_S = 0.12                               # s: je einmal ganz zu und ganz auf beim ersten Erscheinen, damit das Spiel seinen Bereich kennt


def slerp(a, b, t):
    b = b if a @ b >= 0 else -b; w = math.acos(min(1.0, float(a @ b) / float(np.linalg.norm(a) * np.linalg.norm(b))))
    q = a + t * (b - a) if w < 1e-4 else (math.sin((1 - t) * w) * a + math.sin(t * w) * b) / math.sin(w); return q / np.linalg.norm(q)


class HandLab:
    def __init__(self): self.rts = [Retargeter("left"), Retargeter("right")]; self.start = [None, None]

    def kruemmung(self, s, o):
        """Tracker-Ausgabe -> gewuenschte Kruemmung [Daumen, Zeige .. klein], wie sie im Spiel zu sehen sein soll."""
        rt = self.rts[s]; G, _ = fk(rt.par, rt.t, o["bone_quat"])
        c = np.array([0.0] + [np.interp(beugung(G, [1] + ch[1:]), BEUGUNG, KRUEMMUNG) for ch in CHAINS[1:]])
        W = DAUMENWEG if s else DAUMENWEG * [-1, 1, 1]; L = np.asarray(o["lm"]); p = L[0] + (L[4] - L[0]) * 0.088 / max(float(np.linalg.norm(L[9] - L[0])), 0.04)
        d = W[1:] - W[:-1]; u = np.clip(((p - W[:-1]) * d).sum(1) / (d * d).sum(1), 0, 1); k = int(np.argmin(np.linalg.norm(W[:-1] + u[:, None] * d - p, axis=1)))
        c[0] = (k + u[k]) / len(d)
        z = float(o.get("zu", 0.0)); c[:2] += z * (np.array(PINCH) - c[:2]); return c

    @staticmethod
    def sende(c):
        """Gegenstueck zu den Abzuegen des Spiels (erste 20 %; 60 % beim kleinen Finger neben geschlossenem Mittel-/Ringfinger usw.)."""
        g = np.array(c, float); g[2:] = 0.2 + 0.8 * g[2:]
        if g[2] > 0.9 and g[3] > 0.9: g[4] = 0.6 + 0.4 * c[4]
        elif g[3] > 0.9 and g[4] > 0.9 and g[1] < 0.8: g[2] = 0.6 + 0.4 * c[2]
        return g

    def __call__(self, s, o, now):
        if self.start[s] is None: self.start[s] = now
        n = (now - self.start[s]) / EICH_S; g = self.sende(self.kruemmung(s, o)) if n >= 2 else np.full(5, 1.0 if n < 1 else 0.0)
        q = np.array(o["bone_quat"], float)
        for j in range(3): q[2 + j] = slerp(DAUMEN[0, j], DAUMEN[1, j], g[0])
        if s == 0: x, y, z, w = q[2]; q[2] = [w, -z, y, -x]                 # Mittelhandknochen der linken Hand: gespiegelt (Index-Konvention)
        for f in range(4):
            for j in range(3):
                h = math.radians(OFFEN[f, j] + g[f + 1] * (ZU[f, j] - OFFEN[f, j])) / 2; q[CHAINS[f + 1][1] + j] = [0, 0, math.sin(h), math.cos(h)]
        return dict(o, bone_quat=q)


def fuer(schluessel):
    """Anwendungsschluessel des laufenden VR-Spiels -> Anpassung oder None."""
    return HandLab() if schluessel == HAND_LAB else None

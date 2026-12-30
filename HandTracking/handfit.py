"""Handflaeche als starrer Koerper direkt an die Sehstrahlen einer oder beider Kameras angepasst, mit Bewegungsvorhersage (Kalman-Filter).
Grund (Headset-Test 2026-12-20, "beim Bewegen zittern sie immer noch relativ stark"): die Punkte wackeln im Bild nur ~1 Pixel, die Hand ist
dort aber nur ~75 Pixel lang und die Kameras liegen eng beieinander. Einzeln trianguliert springt die Drehung deshalb 6-16 Grad je Bild.
Hier zaehlt jede Richtung so viel, wie sie wirklich gemessen ist: quer zum Strahl genau, in der Tiefe wenig. Mit bekannter Handgroesse
reicht auch ein Auge. Grundgedanke wie MEgATrack (Han u. a., SIGGRAPH 2020): starres Handmodell, Fehler im Bild, beide Kameras zusammen.
UmeTrack (Han u. a., SIGGRAPH Asia 2022; Lizenz CC BY-NC 4.0, daher nicht im Projekt) offline auf 448 Bildern des Tests 2026-12-20 geprueft:
passt auf PSVR2-Bilder (Abstand zur 2D-Erkennung Median 7,1 px, unser Tracker 4,9 px), braucht aber 290 ms je Bild auf der CPU -> nicht uebernommen."""
import math
import numpy as np
from retarget import PALM_LM, m2q, q2m

HALTEN = 0.4                                             # s: danach neu anfangen
GEWICHT = np.array([3.0, 1, 1, 1, 1, 0.3])               # Deckung mit dem Skelett: Handgelenk zaehlt mehr, Daumenwurzel wenig ("ein bisschen versetzt, schraeg")


def starr(A, B, w):
    """Beste Drehung/Verschiebung B ~ p + R A (gewichtet)."""
    w = w / w.sum(); a, b = w @ A, w @ B; U, _, V = np.linalg.svd(((A - a) * w[:, None]).T @ (B - b))
    R = V.T @ np.diag([1, 1, np.sign(np.linalg.det(V.T @ U.T)) or 1]) @ U.T; return b - R @ a, R


def dreh(v):
    a = float(np.linalg.norm(v))
    if a < 1e-9: return np.eye(3)
    k = v / a; K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]]); return np.eye(3) + math.sin(a) * K + (1 - math.cos(a)) * K @ K


class HandFit:
    SIGMA = 0.016                                        # rad: Messfehler eines Punkts samt der Fehler, die benachbarte Bilder teilen (abgestimmt an Test 2026-12-20)
    RUHE, TEMPO_P, TEMPO_R = 0.03, 0.5, 5.0              # ruhige Hand: nur dieser Anteil vom Ruck; volle Beweglichkeit ab so viel m/s bzw. rad/s
    RUCK_P, RUCK_R = 10.0, 60.0                          # m/s^2, rad/s^2: so stark aendert sich die Geschwindigkeit ueblicherweise
    FORM_MAX = 0.02                                      # m: so weit darf ein gelernter Handflaechenpunkt von der Vorlage weg
    LERNEN = 0.02                                        # Anteil je Bild fuer Form und Groesse der Hand

    def __init__(self, rt): self.A = rt.A - rt.Pr[1]; self.form = self.A.copy(); self.n = 0; self.t = -1e9; self.p = None

    def vorher(self, now):
        """Vorhergesagte Lage (pos, R) oder None, wenn die Spur zu alt ist."""
        dt = now - self.t
        return None if self.p is None or not 0 < dt < HALTEN else (self.p + self.v[:3] * min(dt, 0.1), dreh(self.v[3:] * min(dt, 0.1)) @ self.R)

    def punkte(self, pos, R): return pos + self.form @ R.T

    def start(self, P, now):
        B = P[PALM_LM]; self.p, self.R = starr(self.form, B, GEWICHT); self.v = np.zeros(6); self.t = now
        self.V = np.diag([2e-4] * 3 + [0.04] * 3 + [0.5] * 3 + [10.0] * 3)

    def __call__(self, strahlen, now, P=None, maske=None):
        """strahlen = [(d (21,3), o), ...] der Augen, die die Hand sehen; P = triangulierte Punkte, wenn beide. -> (pos, R, mittlerer Bildfehler)."""
        v = self.vorher(now)
        if v is None or (P is not None and np.linalg.norm(P[0] - v[0]) > 0.12):
            if P is None: return None
            self.start(P, now); v = (self.p, self.R); dt = 0.0
        else: dt = now - self.t
        F = np.eye(12); F[:6, 6:] = np.eye(6) * dt; k = [self.RUHE + (1 - self.RUHE) * min(1.0, float(np.linalg.norm(x)) / g) for x, g in ((self.v[:3], self.TEMPO_P), (self.v[3:], self.TEMPO_R))]
        q = np.repeat([(self.RUCK_P * k[0]) ** 2, (self.RUCK_R * k[1]) ** 2], 3) * max(dt, 1e-3) * 0.02
        V = F @ self.V @ F.T; V[range(6), range(6)] += q * dt ** 2 / 3; V[range(6, 12), range(6, 12)] += q
        V[range(6), range(6, 12)] += q * dt / 2; V[range(6, 12), range(6)] += q * dt / 2
        g = np.ones(6) if maske is None else np.where(np.asarray(maske)[PALM_LM], 0.05, 1.0); p, R = v; x = np.zeros(12); Vi = None; E = []
        for d, o in strahlen:
            d = d[PALM_LM]; e1 = np.cross(d, [0.0, 1.0, 0.0]); e1 /= np.linalg.norm(e1, axis=1, keepdims=True); E.append((np.stack([e1, np.cross(d, e1)], 1), d, o))
        for lauf in range(3):
            r = self.form @ R.T; X = p + r; J, e = [], []
            for Q, d, o in E:
                z = np.maximum(np.einsum("ij,ij->i", X - o, d), 0.05)[:, None]; B = Q / z[..., None]; e.append(np.einsum("jab,jb->ja", B, X - o).ravel())
                J.append(np.concatenate([B, np.cross(r[:, None], B)], 2).reshape(-1, 6))
            J, e = np.concatenate(J), np.concatenate(e); w = np.tile(np.repeat(g, 2), len(E)) * np.minimum(1.0, 2.5 * self.SIGMA / np.maximum(np.abs(e), 1e-9)) / self.SIGMA ** 2
            if Vi is None:                               # Ueberraschung (schneller Antritt): Vorhersage weniger trauen
                f = float(np.mean(e ** 2) / (self.SIGMA ** 2 + np.einsum("ia,ab,ib->i", J, V[:6, :6], J).mean()))
                if f > 1.5: V = V * min(f, 30.0)
                Vi = np.linalg.inv(V)
            if lauf == 2: break
            A = Vi.copy(); A[:6, :6] += (J * w[:, None]).T @ J; b = -Vi @ x; b[:6] -= J.T @ (w * e); s = np.linalg.solve(A, b)
            x += s; p = p + s[:3]; R = dreh(s[3:6]) @ R
        if not (np.isfinite(p).all() and np.isfinite(R).all()): self.p = None; return None
        self.V = np.linalg.inv(A); self.V = (self.V + self.V.T) / 2; self.v = self.v + x[6:]; self.p, self.R, self.t = p, R, now
        if P is not None and len(strahlen) == 2: self.lerne((P[PALM_LM] - p) @ R, g)
        return p, R, float(np.sqrt(np.mean(e ** 2)))

    def lerne(self, L, g):
        """Form der Handflaeche nachfuehren (Erkennung und Skelett setzen die Punkte nicht an dieselben Stellen); der Rahmen bleibt am Skelett."""
        # auch gegen die Skelett-Vorlage: sonst wandert die Form in 3-cm-Schritten weg (Mitschnitt 2026-12-24_113755: rechts 31 mm, offene Hand
        # P50 11 -> 4,5 px; ueber alle Schritte zweier Tests Summe der Mediane 114 -> 105 px, Lernen ganz aus war schlechter)
        if g.min() < 1 or np.linalg.norm(L - self.form, axis=1).max() > 0.03 or np.linalg.norm(L - self.A * self.groesse(), axis=1).max() > self.FORM_MAX: return
        self.n += 1; self.form += max(self.LERNEN, 1 / (self.n + 5)) * (L - self.form); k = self.groesse(); q, R = starr(self.A * k, self.form, GEWICHT); self.form = (self.form - q) @ R

    def groesse(self): return float(np.linalg.norm(self.form[1:5] - self.form[0], axis=1).mean() / np.linalg.norm(self.A[1:5] - self.A[0], axis=1).mean())

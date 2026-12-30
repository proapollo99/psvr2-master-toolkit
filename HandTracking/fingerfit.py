"""Finger als Ganzes messen statt Punkt fuer Punkt: je Finger ein Gelenkmodell (feste Knochenlaengen, Scharnierachsen) direkt an die
Sehstrahlen beider Kameras angepasst, mit Vorhersage aus dem vorigen Bild (Kalman, 5 Finger gleichzeitig).
Grund (Headset-Test 2026-12-20): die Tiefe eines einzeln triangulierten Fingerpunkts ist so ungenau, dass die Beugung von Bild zu Bild
6-10 Grad (P90 18-36) springt; jeder Filter dahinter tauscht Zittern nur gegen Verzoegerung. Hier zaehlt, was das Bild genau zeigt (quer
zum Strahl), und die Tiefe folgt aus den Knochenlaengen."""
import numpy as np
from retarget import unit

# Handmasse in m bei Groesse 1, gemessen im Headset-Test 2026-12-20 (Glieder der Handerkennung sind 15-25 % kuerzer als im SteamVR-Skelett);
# nur Startwert, jede Hand wird waehrend des Tragens nachgelernt
GLIED_M = np.array([[36, 31, 24.5], [44, 25, 20], [46.5, 27, 22], [41, 25.5, 20], [33, 21.5, 18]]) / 1000
KNOECHEL = [1, 5, 9, 13, 17]
GLIED = np.array([[2, 3, 4], [6, 7, 8], [10, 11, 12], [14, 15, 16], [18, 19, 20]])
HALTEN = 0.4                                             # s: danach neu anfangen
G = np.radians
# Zustand je Finger: Grund-, Mittel-, Endgelenk beugen, Grundgelenk seitlich, Drehung um die Fingerachse (nur Daumen nennenswert)
STREU = G(np.array([[30, 30, 35, 30, 30]] + [[45, 50, 30, 10, 3]] * 4, float))        # so weit streuen die Gelenke
UNTEN = G(np.array([[-40, -25, -30, -50, -50]] + [[-35, -5, -5, -22, -8]] * 4, float))
OBEN = G(np.array([[70, 75, 90, 50, 50]] + [[95, 115, 85, 22, 8]] * 4, float))


class FingerFit:
    SIGMA = 0.010                                        # rad: Messfehler eines Fingerpunkts im Bild (rund 4,5 Pixel)
    BESSER, BILDER = 0.9, 2                              # andere Loesung erst, wenn ihr Bildfehler so viel kleiner ist, so viele Bilder lang
    ZUG = 20.0                                           # Grad: so locker zieht die Triangulation mit (holt aus einer falschen Loesung heraus)
    TEMPO = 2.5                                          # rad je Wurzel(s): so schnell darf sich ein Gelenk aendern

    def __init__(self, rt, rechts):
        from retarget import CHAINS
        self.rt = rt; n = rt.Fr[:, 2] * (1 if rechts else -1); self.b, self.p0, self.h, self.l = np.zeros((5, 3)), np.zeros((5, 3)), np.zeros((5, 3)), GLIED_M.copy()
        for f, ch in enumerate(CHAINS):
            c = ch[-4:]; X = rt.Pr[c]; self.b[f] = X[0]; 
            if f: h = rt.achse[f]
            else:                                        # Daumen: Achse des Modells, Beugen zur Hand hin
                h = unit(rt.Rr[c[1]][:, 2]); h = h if np.cross(h, X[1] - X[0]) @ (rt.Pr[CHAINS[2][1]] - X[0]) > 0 else -h
            d = X[1] - X[0] if f == 0 else X[1] - X[0] - n * ((X[1] - X[0]) @ n)            # gestreckt: in der Handflaechenebene
            p = unit(d - h * (d @ h)); self.p0[f], self.h[f] = p, h
        self.fl = np.cross(self.h, self.p0); self.x = None; self.t = -1e9; self.groesse = 1.0
        self.wurzel = rt.Pr[1].copy(); self.b = self.b - self.wurzel; self.wechsel = np.zeros(5)

    def winkel(self, loc):
        """Gelenkwinkel aus den triangulierten Punkten (Handraum ab Handgelenk, Referenzgroesse)."""
        K = loc[KNOECHEL]; v = np.diff(np.concatenate([K[:, None], loc[GLIED]], 1), axis=1); v /= np.maximum(np.linalg.norm(v, axis=2, keepdims=True), 1e-6)
        x = np.zeros((5, 5)); w = np.arctan2(np.einsum("fka,fa->fk", v, self.fl), np.einsum("fka,fa->fk", v, self.p0))
        w = np.where(w < G(-60), w + 2 * np.pi, w); x[:, 0] = w[:, 0]; d = np.diff(w, axis=1); x[:, 1:3] = (d + np.pi) % (2 * np.pi) - np.pi
        x[:, 3] = np.arcsin(np.clip(np.einsum("fa,fa->f", v[:, 0], self.h), -1, 1)); return np.clip(x, UNTEN, OBEN)

    def lerne(self, loc, x):
        """Handmasse nachfuehren, nur bei offener Hand: dort ist die Triangulation am genauesten."""
        if np.abs(x[1:, :3]).sum(1).max() > G(70): return
        v = np.diff(np.concatenate([loc[KNOECHEL][:, None], loc[GLIED]], 1), axis=1); l = np.linalg.norm(v, axis=2)
        self.l += 0.01 * (np.clip(l, 0.8 * GLIED_M, 1.25 * GLIED_M) - self.l); self.b += 0.01 * np.clip(loc[KNOECHEL] - self.b, -0.01, 0.01)

    def punkte(self, x):
        """x (..., 5, 5) -> (..., 5, 3, 3) Punkte der drei Glieder im Handraum (Referenzgroesse)."""
        s, c = np.sin(x[..., 3, None]), np.cos(x[..., 3, None]); p = c * self.p0 + s * self.h; h = c * self.h - s * self.p0       # seitlich
        s, c = np.sin(x[..., 4, None]), np.cos(x[..., 4, None]); fl = c * self.fl + s * h                                        # um die Achse
        w = np.cumsum(x[..., :3], -1)[..., None]; d = np.cos(w) * p[..., None, :] + np.sin(w) * fl[..., None, :]
        return self.b[:, None] + np.cumsum(d * self.l[..., None], -2)

    def __call__(self, P, strahlen, now, maske=None, pose=None, groesse=None):
        """P (21,3) trianguliert, strahlen = ((d, o), (d, o)) je Auge im selben Raum -> P mit den Fingern des Modells (oder P, wenn es nicht geht)."""
        r = self.rt.pose(P) if pose is None else pose
        if r is None: return P
        pos, R = r; L = np.linalg.norm(P[[5, 9, 13, 17]] - P[0], axis=1).mean() / np.linalg.norm(self.rt.Pr[[7, 12, 17, 22]] - self.rt.Pr[1], axis=1).mean()
        dt = now - self.t; neu = self.x is None or not 0 < dt < HALTEN
        self.groesse += (0.02 if not neu else 0.2) * (float(np.clip(L, 0.75, 1.3)) - self.groesse); self.t = now
        if groesse is not None: self.groesse = groesse
        loc = (P - pos) @ R / self.groesse; xt = self.winkel(loc); self.lerne(loc, xt)
        if neu: self.x = xt.copy(); V = np.stack([np.diag(s ** 2) for s in STREU])
        else: V = self.V + np.eye(5) * (self.TEMPO ** 2 * dt) * (STREU / G(45))[:, None, :] ** 2
        V = np.linalg.inv(np.linalg.inv(V) + np.stack([np.diag(1 / (3 * s) ** 2) for s in STREU]))                                 # schwacher Zug zur Mitte
        B = []; Km = pos + self.groesse * self.b @ R.T                                        # je Auge: Querrichtungen der Strahlen, geteilt durch die Entfernung
        for d, o in strahlen:
            e1 = np.cross(d, [0.0, 1.0, 0.0]); e1 /= np.linalg.norm(e1, axis=1, keepdims=True); e2 = np.cross(d, e1)
            E = np.stack([e1, e2], 1); z = np.einsum("ij,ij->i", P - o, d)[:, None, None]; E = E / np.maximum(z, 0.05)
            B.append((E[GLIED], o, np.einsum("fab,fb->fa", E[KNOECHEL], Km - o)))              # Knoechelfehler abziehen: es zaehlt die Lage zum Knoechel
        x0 = self.x
        T = np.eye(5) * np.array([1, 1, 1, 1, 0.0]) / G(self.ZUG) ** 2; Vi = np.linalg.inv(V); V = np.linalg.inv(Vi + T); x0 = np.einsum("fab,fb->fa", V, np.einsum("fab,fb->fa", Vi, x0) + xt @ T)
        gew = np.ones((5, 3)) if maske is None else np.where(np.asarray(maske)[GLIED], 1e-3, 1.0)
        x, A, c = self.passe(x0, V, pos, R, B, gew, 3); Vn = np.linalg.inv(A)
        # Zweite Loesung ab der Triangulation: im Bild sehen Faust und gestreckte Hand zur Kamera aehnlich aus, die Spur kann in der falschen haengen
        weit = np.abs(x[:, :3].sum(1) - xt[:, :3].sum(1)) > G(40)
        if weit.any():
            V2 = np.stack([np.diag(s ** 2) for s in STREU]); x2, A2, c2 = self.passe(xt, V2, pos, R, B, gew, 3)
            self.wechsel = np.where(weit & (c2 < self.BESSER * c), self.wechsel + 1, np.maximum(0, self.wechsel - 1)); k = self.wechsel >= (self.BILDER if not neu else 1)
            x[k], Vn[k] = x2[k], np.linalg.inv(A2)[k]; self.wechsel[k] = 0
        else: self.wechsel[:] = 0
        if not np.isfinite(x).all(): self.x = None; return P
        self.x, self.V = x, Vn; Z = np.array(P, float)
        Z[KNOECHEL[1:]] = Km[1:]; Z[0] = pos; Z[GLIED[1:]] = pos + self.groesse * self.punkte(x)[1:] @ R.T; return Z      # Daumen: direkte Messung (sein Sattelgelenk passt nicht auf feste Achsen)

    def passe(self, x0, V, pos, R, B, gew, lauf):
        """Gauss-Newton je Finger um x0 (Vorwissen V). -> (Winkel, Informationsmatrix, mittlerer Bildfehler in SIGMA^2)."""
        x = x0.copy(); Vi = np.linalg.inv(V); eps = 1e-3
        for i in range(lauf + 1):
            X = np.repeat(x[None], 6, 0); X[np.arange(1, 6), :, np.arange(5)] += eps
            Q = pos + self.groesse * self.punkte(X) @ R.T                                     # (6, 5, 3, 3)
            res = np.concatenate([np.einsum("fkab,nfkb->nfka", E, Q - o) - kn[None, :, None] for E, o, kn in B], -1)       # (6, 5, 3, 4)
            e = res[0]; w = gew[..., None] * np.minimum(1.0, 2.5 * self.SIGMA / np.maximum(np.abs(e), 1e-9)) / self.SIGMA ** 2
            if i == lauf: return x, A, (w * e ** 2).mean((1, 2))
            n = 6 * len(B); w = w.reshape(5, n); J = np.moveaxis((res[1:] - e) / eps, 0, -1).reshape(5, n, 5)
            A = np.einsum("fi,fia,fib->fab", w, J, J) + Vi; g = np.einsum("fi,fia,fi->fa", w, J, e.reshape(5, n)) + np.einsum("fab,fb->fa", Vi, x - x0)
            x = np.clip(x - np.linalg.solve(A, g[..., None])[..., 0], UNTEN, OBEN)

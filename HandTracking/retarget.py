"""MediaPipe-Handpunkte (21, Kopfraum, Meter, OpenVR: y oben, -z vorn) -> Handpose + 31 Knochen (Elternraum).
Alles wird im Rahmen der Referenzhand (OpenVR-Bindpose, Wurzel Ry180) gerechnet; Rahmen aus Handgelenk/Zeige-/Mittel-/Kleinfinger-Grundgelenk."""
import json, math, os
import numpy as np

HIER = os.path.dirname(os.path.abspath(__file__))
ROOT_Q = np.array([0.0, 1.0, 0.0, 0.0])  # Ry180 (x,y,z,w): glb-Finger +Z -> OpenVR -Z
# Knochenkette -> MediaPipe-Index je Knochenursprung (Knochen 0/1 Wurzel/Handgelenk, Aux 26-30 ungetrieben)
CHAINS = [[2, 3, 4, 5], [6, 7, 8, 9, 10], [11, 12, 13, 14, 15], [16, 17, 18, 19, 20], [21, 22, 23, 24, 25]]
LM = [[1, 2, 3, 4], [0, 5, 6, 7, 8], [0, 9, 10, 11, 12], [0, 13, 14, 15, 16], [0, 17, 18, 19, 20]]


PALM_LM = [0, 5, 9, 13, 17, 1]      # MediaPipe-Punkte der Handflaeche
PALM_B = [1, 7, 12, 17, 22, 2]     # passende Knochenursprunge der Referenzhand


def kreuz(a, b):
    """Kreuzprodukt zweier 3er-Vektoren (np.cross braucht dafuer ~20x so lang)."""
    ax, ay, az = float(a[0]), float(a[1]), float(a[2]); bx, by, bz = float(b[0]), float(b[1]), float(b[2])
    return np.array([ay*bz-az*by, az*bx-ax*bz, ax*by-ay*bx])


def q2m(q):
    x, y, z, w = float(q[0]), float(q[1]), float(q[2]), float(q[3])
    return np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
                     [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                     [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])


def m2q(m):
    t = np.trace(m)
    if t > 0:
        s = np.sqrt(t+1)*2; q = [(m[2,1]-m[1,2])/s, (m[0,2]-m[2,0])/s, (m[1,0]-m[0,1])/s, s/4]
    elif m[0,0] > m[1,1] and m[0,0] > m[2,2]:
        s = np.sqrt(1+m[0,0]-m[1,1]-m[2,2])*2; q = [s/4, (m[0,1]+m[1,0])/s, (m[0,2]+m[2,0])/s, (m[2,1]-m[1,2])/s]
    elif m[1,1] > m[2,2]:
        s = np.sqrt(1+m[1,1]-m[0,0]-m[2,2])*2; q = [(m[0,1]+m[1,0])/s, s/4, (m[1,2]+m[2,1])/s, (m[0,2]-m[2,0])/s]
    else:
        s = np.sqrt(1+m[2,2]-m[0,0]-m[1,1])*2; q = [(m[0,2]+m[2,0])/s, (m[1,2]+m[2,1])/s, s/4, (m[1,0]-m[0,1])/s]
    q = np.array(q); return q/math.sqrt(float(q@q))


def swing(u, v):
    """Kuerzeste Drehung u->v (Einheitsvektoren) als Matrix."""
    c = float(np.dot(u, v))
    if c < -0.999999:  # antiparallel: beliebige Senkrechte
        a = kreuz(u, [1, 0, 0])
        if np.linalg.norm(a) < 1e-6: a = kreuz(u, [0, 1, 0])
        a /= np.linalg.norm(a); return 2*np.outer(a, a)-np.eye(3)
    k = kreuz(u, v); K = np.array([[0,-k[2],k[1]],[k[2],0,-k[0]],[-k[1],k[0],0]])
    return np.eye(3)+K+K@K/(1+c)


def unit(v):
    n = math.sqrt(float(v@v)); return v/n if n > 1e-9 else None


def frame(w, i, m, p):
    a = unit(m-w); n = unit(kreuz(i-w, p-w))
    if a is None or n is None: return None
    n = unit(n-a*np.dot(n, a))
    return None if n is None else np.stack([a, kreuz(n, a), n], axis=1)


def load_ref(side):
    """side 'left'/'right' -> (parent, t[31,3] in m, q_local[31,4])"""
    b = json.load(open(os.path.join(HIER, "treiber", "skeleton_referenz.json")))[side]
    assert len(b) == 31
    par = [x["parent"] for x in b]
    t = np.array([x["t"] for x in b])*100.0
    q = np.array([x["q"] for x in b]); q[0] = ROOT_Q
    return par, t, q


def fk(par, t, ql):
    """-> Weltlage (Handgelenkraum = Wurzel) von Positionen und Rotationsmatrizen."""
    n = len(par); R = [None]*n; P = np.zeros((n, 3))
    for j in range(n):
        r = q2m(ql[j])
        if par[j] < 0: R[j] = r; P[j] = t[j]
        else: R[j] = R[par[j]]@r; P[j] = P[par[j]]+R[par[j]]@t[j]
    return P, R


def beugung(Q, lm):
    """Summe der Beugewinkel (Grad) entlang eines Fingers (Mittelhand -> Spitze)."""
    v = [Q[lm[k+1]]-Q[lm[k]] for k in range(len(lm)-1)]; v = [x/max(np.linalg.norm(x), 1e-9) for x in v]
    return float(sum(np.degrees(np.arccos(np.clip(v[k]@v[k+1], -1, 1))) for k in range(len(v)-1)))


class Retargeter:
    def __init__(self, side):
        self.par, self.t, self.q = load_ref(side)
        self.Pr, self.Rr = fk(self.par, self.t, self.q)
        w = self.Pr[1]
        self.Fr = frame(w, self.Pr[7], self.Pr[12], self.Pr[22])
        self.A = self.Pr[PALM_B]; self.mA = self.A.mean(0)
        self.rest_reach = np.linalg.norm(self.Pr[10]-w)
        # Scharnierachse je Finger (Hand-Ruheraum): senkrecht zu Fingerrichtung und Handflaechennormale. Beugen dreht um diese Achse
        # zur Handflaeche hin (gleiche Konvention wie handposen.beuge); alle Fingergelenke eines Fingers sind dazu parallel.
        n_s = self.Fr[:, 2]*(1 if side == "right" else -1); self.achse = {}
        for f, ch in enumerate(CHAINS[1:], 1):
            h = unit(self.Rr[ch[1]][:, 2])                                 # Beugeachse des Modells (Knochen laengs x, Beugen um z)
            self.achse[f] = h if kreuz(h, self.Pr[ch[2]]-self.Pr[ch[1]])@n_s >= 0 else -h
        # Ruhewinkel je Gelenk (Grenzen gelten als Abweichung davon - Finger sind in Ruhe leicht gespreizt/gebeugt)
        self.ruhe = {}
        for f, ch in enumerate(CHAINS[1:], 1):
            pts = [self.Pr[1]]+[self.Pr[c] for c in ch[1:]]
            for k in (1, 2, 3):
                h = self.achse[f]; p = unit(pts[k]-pts[k-1]); p = unit(p-h*(p@h)); u = unit(pts[k+1]-pts[k]); fl = unit(kreuz(h, p))
                self.ruhe[f, k] = (np.degrees(np.arctan2(u@fl, u@p)), np.degrees(np.arcsin(np.clip(u@self.achse[f], -1, 1))))

    # Gelenkgrenzen Finger (Grad, gegenueber Ruhelage): Grundgelenk beugen/strecken und seitlich, Mittel-/Endgelenk nur beugen.
    # Verrauschte MediaPipe-Punkte (Faust: Finger verdeckt) sonst -> Glieder nach hinten oder seitlich geknickt ("bricht die Finger").
    GRENZE = {1: (-35.0, 95.0, 25.0), 2: (-15.0, 115.0, 15.0), 3: (-15.0, 80.0, 15.0)}   # Abweichung von der Ruhelage

    # Live-Test 2026-12-19: ein einzeln ganz eingeknickter Finger kam nur mit ~120 Grad Gesamtbeugung an (Faust ~200): MediaPipe misst
    # einzelne stark gebeugte Finger zu flach. Beugung ueber VERST_AB Grad je Gelenk daher verstaerkt, begrenzt auf GRENZE.
    # 2026-12-20: 1,4 -> 1,2, weil fingerfit die Beugung genauer misst (Abnahme Faust: kleiner Finger 28 -> 17 Grad Fehler; echte Faeuste gleich).
    # 2026-12-23 (Nutzer: Faust "weder noch"): Faust kam mit Grund-/Mittelgelenk nur 62-81 Grad an -> 1,55 (offline: 78-96 Grad,
    # Einzelfinger und Pinch unveraendert). Zuruecknehmen: alte Werte 1,075 / 1,2.
    VERST_AB, VERST = 20.0, {1: 1.55, 2: 1.55, 3: 1.2}
    # 4-Kamera-Test 2026-12-23 (Nutzer: "Faust geht fast gar nicht, die einzelnen Finger knicken"): geschlossene Faust kam mit Mittelgelenk
    # 90-105, Endgelenk nur 15-36 Grad an (schon die Triangulation: 27-36) -> Finger sahen geknickt aus. Die Handerkennung sieht die
    # verdeckten Fingerspitzen in der Faust kaum; anatomisch beugt das Endgelenk mit etwa 2/3 des Mittelgelenks mit.
    KOPPLUNG = 2.0 / 3.0

    def gelenk_grenze(self, p, uo, k, f, pb=None):
        """uo (beobachtete Gliedrichtung, Ruheraum) relativ zur Richtung p des (schon begrenzten) Elternglieds auf den erlaubten Bereich
        begrenzen: Beugen um die Scharnierachse h des Fingers, seitlich = Anteil entlang h. pb = beobachtete Elternrichtung: der Winkel
        wird gegen sie gemessen, damit eine Verstaerkung am Elternglied den Winkel dieses Glieds nicht wieder auffrisst."""
        h = self.achse[f]; p = unit(p-h*(p@h)); fl = None if p is None else unit(kreuz(h, p))   # orthonormale Basis (p, fl, h)
        m = p if pb is None else unit(pb-h*(pb@h)); ml = None if m is None else unit(kreuz(h, m))
        if fl is None or ml is None: return uo
        lo, hi, seit = self.GRENZE[k]
        phi = math.degrees(math.atan2(uo@ml, uo@m)); psi = math.degrees(math.asin(min(1.0, max(-1.0, uo@h))))
        p0, s0 = self.ruhe[f, k]
        if phi-p0 > self.VERST_AB: phi = p0+self.VERST_AB+(phi-p0-self.VERST_AB)*self.VERST[k]
        if k == 1: self._pip = 0.0       # kein veralteter Wert vom vorigen Finger, falls das Mittelgelenk ohne Messung bleibt
        if k == 3:   # Endgelenk folgt dem Mittelgelenk (Sehnenkopplung, rund 2/3), ab 40 Grad Mittelgelenk eingeblendet
            pip = self._pip
            if pip > 40.0: phi = max(phi, p0 + self.KOPPLUNG * pip * min(1.0, (pip - 40.0) / 30.0))
        phi = min(p0+hi, max(p0+lo, phi)); psi = min(s0+seit, max(s0-seit, psi))
        if k == 2: self._pip = phi - p0
        a, s = math.radians(phi), math.radians(psi)
        return math.cos(s)*(math.cos(a)*p+math.sin(a)*fl)+math.sin(s)*h

    def pose(self, L):
        """Nur Handgelenk-Pose (pos, R) per Kabsch ueber die Handflaechenpunkte, None bei Unsinn."""
        L = np.asarray(L, float)
        if L.shape != (21, 3) or not np.isfinite(L).all(): return None
        B = L[PALM_LM]; mb = B.mean(0); H = (self.A-self.mA).T@(B-mb)
        U, S, Vt = np.linalg.svd(H)
        if S[1] < 1e-5: return None
        R = Vt.T@np.diag([1, 1, np.sign(np.linalg.det(Vt.T@U.T)) or 1])@U.T
        return mb-R@(self.mA-self.Pr[1]), R

    def run(self, L, pose=None):
        """L: (21,3) Kopfraum. -> dict(pos, quat, bone_pos(31,3), bone_quat(31,4), pinch, grip) oder None bei Unsinn."""
        L = np.asarray(L, float)
        if L.shape != (21, 3) or not np.isfinite(L).all(): return None
        B = L[PALM_LM]; mb = B.mean(0)
        H = (self.A-self.mA).T@(B-mb)
        if not np.isfinite(H).all(): return None
        U, S, Vt = np.linalg.svd(H)
        if S[1] < 1e-5: return None            # entartet (Punkte fallen zusammen / auf einer Linie)
        Rc = Vt.T@np.diag([1, 1, np.sign(np.linalg.det(Vt.T@U.T)) or 1])@U.T   # Kabsch ueber 6 Handflaechenpunkte: Rest-Rahmen -> beobachtet
        pos = mb-Rc@(self.mA-self.Pr[1])
        if pose is not None: pos, Rc = pose      # Pose vom Filter vorgegeben (geglaettet)
        Q = (Rc.T@(L-pos).T).T                 # Landmarks im Rest-Rahmen
        Wo = [None]*31; ql = self.q.copy()
        driven = {}
        for ch, lm in zip(CHAINS, LM):
            for k in range(len(ch)):
                driven[ch[k]] = (ch, lm, k)
        for j in range(31):
            par = self.par[j]
            if par < 0: Wo[j] = q2m(ql[j]); continue
            if j in driven:
                ch, lm, k = driven[j]
                if k == 0: eltern_dir = None
                if k + 1 < len(ch):
                    o = self.Pr[1] if (k == 0 and lm[0] == 0) else self.Pr[j]  # Mittelhandknochen: Ursprung = Handgelenk
                    # Drehung relativ zum schon gestellten Elternknochen (nicht zur Ruhelage): sonst verdreht sich ein stark gebeugtes
                    # Glied um seine Laengsachse (Live-Test 2026-12-13 "Faust bricht die Finger": bis 95 Grad Verdrehung)
                    B = Wo[par]@self.Rr[par].T                                   # Elternbewegung gegenueber Ruhe
                    ur = unit(B@(self.Pr[ch[k+1]]-o)); uo = unit(Q[lm[k+1]]-Q[lm[k]])
                    beob = uo
                    if ur is not None and uo is not None and lm[0] == 0 and k >= 1 and eltern_dir is not None:
                        uo = self.gelenk_grenze(eltern_dir, uo, k, CHAINS.index(ch), eltern_beob)
                    eltern_dir, eltern_beob = uo, beob
                    if ur is not None and uo is not None:
                        Wj = swing(ur, uo)@B@self.Rr[j]
                    else: Wj = Wo[par]@q2m(ql[j])
                else: Wj = Wo[par]  # Spitze folgt letztem Glied
                ql[j] = m2q(Wo[par].T@Wj); Wo[j] = Wj
            else:
                Wo[j] = Wo[par]@q2m(ql[j])
        palm = np.linalg.norm(Q[9]-Q[0])
        d = np.linalg.norm(Q[4]-Q[8])*0.088/max(palm, 0.04)   # auf Normhand (Handflaeche 8,8 cm) skaliert
        pinch = float(np.clip(1-(d-0.015)/0.05, 0, 1))
        grip = float(np.clip((np.mean([beugung(Q, LM[f]) for f in (2, 3, 4)])-70.0)/130.0, 0, 1))   # Beugung Mittel-/Ring-/kleiner Finger
        self.einzeln_verstaerken(Q, ql)
        self.faust_halten(Q, ql)
        return dict(pos=pos, quat=m2q(Rc), bone_pos=self.t, bone_quat=ql, pinch=pinch, grip=grip, lm=Q)

    # Headset-Test 2026-12-23 (Nutzer: "beim Faustmachen flippen manche Finger kurz auf ... anatomisch geht das gar nicht"): in der Faust sieht
    # die Erkennung einzelne verdeckte Finger kurz gestreckt. Sind die drei anderen Langfinger zu, bleibt ein Finger zu, bis er AUF_N Bilder
    # in Folge deutlich gestreckt gesehen wird (Zeigen/einzelnen Finger strecken geht weiter). Daumen ausgenommen (im Test gut).
    # Daumen zaehlt mit (Test 2026-12-23), bleibt aber so frei wie der Zeigefinger: Mass ist der Abstand Daumenspitze - Mittelgelenk des
    # Mittelfingers / Handflaeche (Faust Median 0,55, P90 0,95; offene Hand ~1), seine Beugungssumme trennt Faust und Daumen hoch nicht.
    FAUST_ZU, FAUST_ANDERE, FAUST_AUF, AUF_N = 130.0, 90.0, 80.0, 5    # Landmark-Beugung (Summe Grad): sicher zu / andere zu / gestreckt; Bilder
    LOS_F, LOS_N = 2, 5                          # Faust loslassen: so viele Langfinger so viele Bilder klar gestreckt
    DAUMEN_ZU, DAUMEN_AUF = 0.7, 1.2                                      # Abstand (Handflaechen): sicher angelegt / deutlich abgespreizt

    # Headset-Test 2026-12-23 (Nutzer: "Finger beugen hat bei beiden Haenden nicht funktioniert"): beugt man einen Finger allein, waehrend die
    # anderen gestreckt sind, erkennt die Handpose-Erkennung oft nur 60-130 Grad Summe statt ~200 -> der Finger wirkt kaum gebeugt.
    # Dann die Beugung dieses Fingers bis Faktor 1+EINZEL_G verstaerken (offene Finger unter EINZEL_AB bleiben unberuehrt).
    # Nutzertest 2026-12-24: "nur zu 3/4 biegen ... und dann die Ausrichtung schon voll" -> frueher und staerker verstaerken; unter 40 Grad Totzone.
    # fp5 nachgerechnet: Teilbeugungen 58-76 Grad werden 83-117 statt 66-86 angezeigt, offene Hand und Faust unveraendert.
    EINZEL_AB, EINZEL_VOLL, EINZEL_G, EINZEL_ANDERE, EINZEL_MAX = 40.0, 70.0, 1.0, 70.0, 210.0

    def einzeln_verstaerken(self, Q, ql):
        b = {f: beugung(Q, LM[f]) for f in (1, 2, 3, 4)}
        for f in (1, 2, 3, 4):
            if b[f] <= self.EINZEL_AB: continue
            # gekoppelte Nachbarn (Mittel+Ring, Ring+klein) duerfen mitgebeugt sein: Kontext = der am wenigsten gebeugte andere Finger
            if min(b[g] for g in b if g != f) > self.EINZEL_ANDERE: continue
            if f == 1 and np.linalg.norm(Q[4]-Q[8]) < 0.8*np.linalg.norm(Q[9]-Q[0]): continue   # Pinch: Zeigefinger beugt sich zum Daumen, nicht verstaerken
            k = min(1+self.EINZEL_G*min((b[f]-self.EINZEL_AB)/(self.EINZEL_VOLL-self.EINZEL_AB), 1.0), max(self.EINZEL_MAX/b[f], 1.0))
            for j in CHAINS[f][1:-1]:
                d = m2q(q2m(self.q[j]).T@q2m(ql[j])); w = float(np.clip(abs(d[3]), -1, 1)); s = math.sqrt(max(1-w*w, 0.0))
                if s < 1e-6: continue
                a = 2*math.acos(w)*k; ax = d[:3]*np.sign(d[3])/s
                ql[j] = m2q(q2m(self.q[j])@q2m(np.r_[ax*math.sin(a/2), math.cos(a/2)]))

    def faust_halten(self, Q, ql):
        if not hasattr(self, "_halt"): self._halt = {}; self._auf = {}; self._hb = {}
        b = {f: beugung(Q, LM[f]) for f in (1, 2, 3, 4)}
        for f in (1, 2, 3, 4): self._auf[f] = self._auf.get(f, 0) + 1 if b[f] < self.FAUST_AUF else 0
        # Nutzertest 2026-12-24: Faust umdrehen (Handruecken zu sich) oeffnete sie halb -> einmal erkannte Faust bleibt, bis 2 Finger klar offen sind
        if all(b[f] > self.FAUST_ZU for f in b): self._faust = True
        elif sum(self._auf[f] >= self.LOS_N for f in b) >= self.LOS_F: self._faust = False; self._hb = {}
        faust = getattr(self, "_faust", False)
        for f in (1, 2, 3, 4):
            andere_zu = faust or all(b[g] > self.FAUST_ANDERE for g in b if g != f)
            if not andere_zu or self._auf[f] >= self.AUF_N: self._halt.pop(f, None)
            if f not in self._halt: self._hb.pop(f, None)
            # in der Faust die am staerksten geschlossene Stellung halten, nicht die letzte knapp ueber FAUST_ZU (Umdrehen: Beugung sinkt langsam)
            if b[f] > self.FAUST_ZU and (not faust or b[f] >= self._hb.get(f, 0.0)): self._halt[f] = ql[CHAINS[f]].copy(); self._hb[f] = b[f]
            elif f in self._halt: ql[CHAINS[f]] = self._halt[f]
            elif andere_zu and b[f] > self.FAUST_AUF and self._auf[f] == 0:
                # Nutzertest 2026-12-23 "wenn 4 Finger in Position sind, soll der 5. da auch bleiben": nie sicher zu gesehen (Zeigefinger hinter dem
                # Daumen) -> Beugung des Nachbarfingers uebernehmen (lokale Drehung gegen Ruhe, in der Faust je Glied ~10 Grad gleich)
                g = 2 if f == 1 else f-1
                if b[g] > b[f]:
                    for j, k in zip(CHAINS[f][1:-1], CHAINS[g][1:-1]): ql[j] = m2q(q2m(self.q[j])@q2m(self.q[k]).T@q2m(ql[k]))
        d = float(np.linalg.norm(Q[4]-Q[10])/max(np.linalg.norm(Q[9]-Q[0]), 1e-9))
        self._auf[0] = self._auf.get(0, 0) + 1 if d > self.DAUMEN_AUF else 0
        if not (faust or all(x > self.FAUST_ANDERE for x in b.values())) or self._auf[0] >= self.AUF_N: self._halt.pop(0, None)
        elif d < self.DAUMEN_ZU: self._halt[0] = ql[CHAINS[0]].copy()
        elif 0 in self._halt: ql[CHAINS[0]] = self._halt[0]

    BERUEHR = 0.012                              # m: Abstand der Spitzenknochen, wenn sich Daumen und Zeigefinger beruehren (Fingerdicke)

    def beruehre(self, ql, w):
        """Pinch am SteamVR-Skelett schliessen: dessen Finger sind laenger als die gemessenen, gleiche Richtungen liessen eine Luecke.
        Daumen- und Zeigefingergelenke drehen sich anteilig w (0..1) aufeinander zu (zyklischer Koordinatenabstieg, wenige Grad je Gelenk)."""
        ql = np.array(ql, float); ketten = ((CHAINS[0], 0.7), (CHAINS[1][1:], 0.3))
        P, R = fk(self.par, self.t, ql); a, b = P[CHAINS[0][-1]], P[CHAINS[1][-1]]; v = b-a; d = float(np.linalg.norm(v))
        if d <= self.BERUEHR: return ql
        weg = v/d*(d-self.BERUEHR)*w; ziele = (a+0.7*weg, b-0.3*weg)
        for (ch, _), ziel in zip(ketten, ziele):
            for _ in range(4):
                for k in range(len(ch)-2, -1, -1):
                    j = ch[k]; P, R = fk(self.par, self.t, ql); u, z = unit(P[ch[-1]]-P[j]), unit(ziel-P[j])
                    if u is None or z is None: continue
                    ql[j] = m2q(R[self.par[j]].T@swing(u, z)@R[j])
                if np.linalg.norm(fk(self.par, self.t, ql)[0][ch[-1]]-ziel) < 0.002: break
        return ql

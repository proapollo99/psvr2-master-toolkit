"""Verfolgung beider Haende aus Detektionen beider Augen: Stereo-Paarung, Mono-Nachfuehrung, Ausreisserfilter, Glaettung, Skelett.
Ohne Kamera/OpenVR nutzbar (Offline-Versuche mit dienst-unabhaengigen Detektionen)."""
import copy
import numpy as np
from collections import deque
import geom
from retarget import Retargeter, LM, beugung, PALM_LM, q2m, m2q, CHAINS
ANDERE = sum(CHAINS[2:], [])     # Skelettknochen von Mittel-, Ring- und kleinem Finger
from fingerfit import FingerFit
from handfit import HandFit, starr, GEWICHT

# fp7 (Haende hochkant vor dem Gesicht): Labels zufaellig, rechte Spur sprang auf die linke Hand (171 Bilder). Besitzer 2026-12-24:
# Seiten fest, Hand darf nur ein Stueck ueber die Mitte (Kopfraum x). fp7/fp6: falsche Seite 171/169 -> 0, Spruenge rechts 21/27 -> 10/13.
SEITE_FEST = 0.04                    # m
KREUZ_STETIG = 0.05                  # m: Spur, die im letzten Bild (< 0,1 s) so nah lag, darf stetig ueber die Mitte (Besitzer: kreuzen bis Armlaenge)
# Virtueller Arm: Handgelenk hoechstens Armlaenge (einstellungen.json "armlaenge") + 20 % von der geschaetzten Schulter (Kopfraum)
SCHULTER = (0.18, -0.22, 0.10)       # m: rechte Schulter relativ zum Headset (links gespiegelt), Schaetzwert
ARM_STD, ARM_TOL = 0.60, 1.2
# Handgelenk gegen den geschaetzten Unterarm (Besitzer 2026-12-25: "anatomisch unmoegliche Handgelenkbewegungen ... das duerfte nicht passieren").
# Normwerte aktiv (AAOS, "Joint Motion: Method of Measuring and Recording"): Beugung 80, Streckung 70, radial 20, ulnar 30, Pronation/Supination je 80 Grad;
# Crisco et al., J Bone Joint Surg Am 2011;93:169-177 (passiv): Beugung 65, Streckung 64, radial 21, ulnar 42. Unterarm nur geschaetzt
# (Schulter-Schaetzung + Zwei-Gelenk-Kette, Ellbogen nach unten-aussen) -> Spielraum HG_RAUM, darueber wird zurueckgedreht.
HG = dict(beug=80.0, streck=70.0, radial=20.0, ulnar=40.0, pron=80.0, sup=80.0); HG_RAUM = (25.0, 25.0, 35.0)   # Grad: Beugung, Abweichung, Drehung
OA_ANTEIL, UA_ANTEIL = 0.50, 0.45     # Ober-/Unterarm als Anteil der Armlaenge (0,60 m -> 30/27 cm)
DREH_MAX = 720.0                      # Grad/s: schneller dreht die angezeigte Hand nicht (v12 ruhig P99 120-270 Grad/s, Spruenge 25-57 Grad/Bild)


def _drehung(ax, grad):
    ax = ax / np.linalg.norm(ax); th = np.radians(grad); K = np.array([[0, -ax[2], ax[1]], [ax[2], 0, -ax[0]], [-ax[1], ax[0], 0]])
    return np.eye(3) + np.sin(th) * K + (1 - np.cos(th)) * K @ K


def handgelenk(o, side, R, t, armlaenge=ARM_STD, tiefe=8):
    """Winkel (Beugung +, Abweichung radial +, Pronation +) gegen den geschaetzten Unterarm; gibt (Pose innerhalb Grenze + Spielraum, Winkel, verletzt)."""
    lm = np.asarray(o["lm"]); Q = q2m(o["quat"]); p = np.asarray(o["pos"]); W = lm[0] @ Q.T + p; vz = 1 if side == 1 else -1
    f = (lm[9] - lm[0]) @ Q.T; f = f / np.linalg.norm(f); r = (lm[5] - lm[17]) @ Q.T; r = r - (r @ f) * f; r = r / np.linalg.norm(r)
    n = -vz * np.cross(f, r)                                          # Handflaeche (v12 Faust, "Handflaechen zu dir": zeigt zum Kopf)
    S = t + R @ np.array([vz * SCHULTER[0], SCHULTER[1], SCHULTER[2]]); oa, ua = OA_ANTEIL * armlaenge, UA_ANTEIL * armlaenge
    d = W - S; L = float(np.linalg.norm(d)); u = d / max(L, 1e-6); L = min(max(L, abs(oa - ua) + 1e-4), oa + ua - 1e-4)
    a = (oa ** 2 - ua ** 2 + L ** 2) / (2 * L); h = np.sqrt(max(oa ** 2 - a ** 2, 0.0))
    e = np.array([0, -1.0, 0]) + 0.3 * vz * R[:, 0]; e = e - (e @ u) * u; e = e / max(np.linalg.norm(e), 1e-6)
    E = S + a * u + h * e; F = W - E; F = F / np.linalg.norm(F)
    r0 = (S - E) - ((S - E) @ F) * F; r0 = r0 / max(np.linalg.norm(r0), 1e-6); rp = r - (r @ F) * F; rp = rp / max(np.linalg.norm(rp), 1e-6)
    w = [float(np.degrees(np.arctan2(-(F @ n), F @ f))), float(np.degrees(np.arcsin(np.clip(-(F @ r), -1, 1)))), -vz * float(np.degrees(np.arctan2(np.cross(r0, rp) @ F, r0 @ rp)))]
    gr = ((-HG["streck"], HG["beug"]), (-HG["ulnar"], HG["radial"]), (-HG["sup"], HG["pron"]))
    ueber = [min(max(x, lo - m), hi + m) - x for x, (lo, hi), m in zip(w, gr, HG_RAUM)]
    if not any(ueber): return o, w, False
    # Rueckdrehen um Hand-Querachse (Beugung), Handflaechennormale (Abweichung), Unterarm (Drehung); Vorzeichen aus den Winkeldefinitionen
    D = _drehung(r, vz * ueber[0]) @ _drehung(n, -vz * ueber[1]) @ _drehung(F, -vz * ueber[2])   # (f, r, n) ist links andershaendig
    Qn = D @ Q; o = dict(o, quat=np.asarray(m2q(Qn), float), pos=W - lm[0] @ Qn.T)
    return (handgelenk(o, side, R, t, armlaenge, tiefe - 1)[0] if tiefe > 1 else o), w, True   # Achsen gekoppelt: wenige Durchgaenge


def drehtempo(o, a, dt):
    """Drehung gegen die zuletzt angezeigte Hand a auf DREH_MAX * dt begrenzen (um das Handgelenk)."""
    Qa, Q = q2m(a["quat"]), q2m(o["quat"]); D = Q @ Qa.T; ang = float(np.degrees(np.arccos(np.clip((np.trace(D) - 1) / 2, -1, 1)))); lim = DREH_MAX * dt
    if ang <= lim or ang < 1e-6: return o, False
    ax = np.array([D[2, 1] - D[1, 2], D[0, 2] - D[2, 0], D[1, 0] - D[0, 1]])
    if np.linalg.norm(ax) < 1e-9: return o, False                  # 180 Grad: macht die Kipp-Sperre
    lm0 = np.asarray(o["lm"])[0]; W = lm0 @ Q.T + np.asarray(o["pos"]); Qn = _drehung(ax, lim) @ Qa
    return dict(o, quat=np.asarray(m2q(Qn), float), pos=W - lm0 @ Qn.T), True
HALTEN = 0.4        # s: letzte gueltige Pose halten
NEU_DREH = 45.0    # Grad: so nah muss das zweite Bild nach einem Neustart an der ersten Drehung liegen
DREH_SPRUNG, DREH_BESTAETIGEN = 45.0, 3   # Grad je Bild / Bilder in Folge, bis ein so grosser Drehsprung gilt
MAX_GAP, DIST, PALM = 0.02, (0.08, 1.0), (0.05, 0.14)   # Strahlabstand m, Handgelenk-Kopf-Abstand m, Handflaeche m
SPRUNG = 0.15       # m: groesster Sprung des Handgelenks zwischen zwei Bildern
V_MAX = 3.0         # m/s: schnellste Handbewegung. Nach Aussetzern (Bewegungsunschaerfe) waechst der erlaubte Sprung mit der Luecke -
                    # Live-Test 2026-12-13: schnelle Bewegung auf/ab -> Hand erst in der Endlage zurueck (Sprung-Sperre bis 0,4 s)
V_AB = (0.2, 0.5)   # m/s: ab hier / voll wird vorausgerechnet
V_HOECHST_S, V_ANTEIL = 0.15, 0.3   # s: so lange gilt die gemessene Geschwindigkeit / Anteil der neuen Messung daran
def sprung_grenze(dt): return SPRUNG + V_MAX * max(0.0, dt - 0.034)
# Unterer Sichtfeldrand (Headset-Test 2026-12-12): Bild dort dunkel (Fisheye-Vignette), MediaPipe raet verdeckte Finger,
# Label und 3D-Haendigkeit kippen. Punkte in dieser Zone gelten als unsicher.
RAND_Y, RAND_X, BILD = 780.0, 12.0, 1016.0
EIN_AUGE_FEHLER = 0.025   # rad: so gut muss das Handmodell zu den Punkten eines einzelnen Auges passen
NUR_EIN_AUGE = 0.7    # s: laenger darf eine Hand nicht an einem Auge haengen, wenn das andere sie deutlich sehen muesste (dann ist sie erfunden)
VERDECKT_WINKEL = 0.3  # rad (17 Grad; Test 2026-12-20 nachgerechnet: Kreuzen weg 7,2 -> 2,6 %): so nah muss die andere Hand von den Augen aus vor dieser liegen
KIPP = (90.0, 1.5, 1.0)  # Grad, s, s (Headset-Test 2026-12-21: Hand kippte 29x um 180 Grad): Drehsprung > 90 Grad gegen die angezeigte Hand = gespiegelte
                         # Messung -> alte Drehung und Finger behalten, Lage nachfuehren; erst wenn er 1 s anhaelt, gilt er
KIPP_RATE = (40.0, 1000.0)  # Grad, Grad/s (Headset-Test 2026-12-22: rechte Hand "drehte sich 360 Grad" = 3 Spruenge zu 80-86 Grad in Folge, knapp unter
                            # KIPP): schneller als 40 Grad + 1000 Grad/s seit der letzten Ausgabe dreht kein Handgelenk -> wie Kippen behandeln
# Loslassen erst nach PINCH_LOS_S (4-Kamera-Test 2026-12-23, Nutzer: "rechts mehr Aussetzer"): Klick riss mitten im Tippen fuer 1-8 Bilder ab
# (Luecken 0,02-0,07 s, echtes Oeffnen beim Tippen ab 0,15 s); mit 0,08 s: rechts 11 -> 0, links 20 -> 6 Luecken, Fehlklicks 19 -> 16
PINCH_AN, PINCH_HALT, PINCH_BEIDE, PINCH_LOS_S = 0.50, 0.80, 0.0, 0.08   # Bildabstand (Mittel beider Augen) an / halten; beide Augen < BEIDE
# Pinch-Absicht (Test 2026-12-24: "wenn man merkt, ich will einen Pinch machen, dass er den automatisch bis ans Ende fuehrt"): Tipper, deren Bild-
# abstand nur bis 0,55-0,77 faellt (Handflaeche zu sich / hochkant), loesten nie aus. Faellt der Abstand binnen FENSTER um HUB und liegt unter
# ABSICHT, gilt das als Pinch; die Anzeige schliesst dann weich bis zur Beruehrung (zu/beruehre), Loesen wie bisher erst beim Oeffnen.
# fp6 (2026-12-24, rechts schwaecher als links): langsame Tipper fielen aus dem 0,35-s-Fenster, quer stand der 3D-Zeigefinger zu gestreckt -> 0,6 s, D3 1,3
PINCH_ABSICHT, PINCH_HUB, PINCH_FENSTER, PINCH_ZEIGE, PINCH_D3, PINCH_MITZU = 0.85, 0.5, 0.6, (60.0, 125.0), 1.3, 25.0
# Sperren gegen Fehlausloeser (Mitschnitte 2026-12-23/24): Hochkant-Haende (Zeigefinger < 60 Grad, Spitzen in 3D > 1 Handflaeche), Zeigefinger
# allein ganz gebeugt (> 125 Grad), Faust schliessen (die anderen Finger beugen im Fenster um mehr als MITZU Grad mit)
PINCH_FAUST = 100.0     # Grad: kleinste Langfinger-Beugung, ab der kein Pinch beginnt (Faust)
PINCH_FEST_GRAD = 45.0  # Grad (Headset-Test 2026-12-22: beim Pinch "ging die Hand wie zur Faust zu, der Mittelfinger rueckte nach" = Mittelfinger
                        # +25 Grad in 100 ms mit dem Zeigefinger): Mittel-/Ring-/kleiner Finger behalten im Pinch ihre Lage von 150 ms davor, ausser sie
                        # beugen sich wirklich (mehr als so viel) - Faust bleibt Faust
WEITER = (0.5, 0.15, 100.0, 0.08)  # s, s, px, m: eine am Bildrand (unter 100 px) verschwindende Hand laeuft 0,5 s abklingend weiter, hoechstens 8 cm
# (Mitschnitte 121008/092853: Weg danach oben 1-5 -> 5-6 cm, unten 3 -> 8-10 cm; ohne 8-cm-Grenze mehr Spruenge beim Wiederfinden)
WIEDER_GLEIT = 1.6  # s: bis zu dieser Messpause (= stehende Hand, HALTEN_AUSGABE) gleitet die Ausgabe zur neuen Lage statt umzuspringen; Mitschnitte 121008/092853: Spruenge > 8 cm beim Wiederkommen 83 -> 0
GLEIT_S = 0.12      # s (Headset-Test 2026-12-22: rechte Hand "springt" = Spur-Neustart setzt sie 10-34 cm hart um): Sprung so lange gleitend ausgeben
MONO_V_EIN = 0.6   # m/s: Lage aus nur einem Auge (fp5 hochkant, Arme heben/senken: Rauschen links 5,7 -> 2,3 mm, P95 22 -> 8 mm; 0,4 traege, Vorhersage als Basis schlechter)
MONO_V = 3.0                                            # m/s: Ein-Augen-Lage springt sonst 9-13 cm pro Bild (gefuehrter Test 2026-12-22: Spruenge 19 -> 13)
LEER_AUSGABE = 0.5    # s: ... aber nur so lange, wenn beide Kameras gar keine weitere Hand mehr sehen (Headset-Test 2026-12-20: Hand blieb vor dem Gesicht stehen)
HALTEN_AUSGABE = 1.5  # s: so lange bleibt die Hand sichtbar stehen (Hand Lab 2026-12-14: "ploppen auf, gehen weg" -> 0,7 auf 1,5 s)
MERK = 3.0          # s: so lange darf eine Hand ueber nur ein Auge (Mono) wieder aufgenommen werden
BESTAETIGEN = 3     # Bilder: so oft hintereinander muss ein Seitenbeleg gegen die laufende Spur stehen, bevor er gilt
TAUSCH_TAU, TAUSCH_AB = 0.15, 5.0   # s / Summe: gesammelter Gegenbeleg bei zwei Haenden, ab dem getauscht wird (je Bild hoechstens 3,4)
GEGEN_S = 1.0       # s: so weit duerfen Gegenbelege zur natuerlichen Anordnung auseinander liegen
PALM_STD = 0.085    # m: Handgelenk -> Mittelfinger-Grundgelenk, wenn noch keine Stereo-Messung vorliegt
# Start einer Hand nur ueber ein Auge: AUS. Ein Auge kann die Seite nicht belegen (Handflaeche fast eben -> Spiegelbild passt auch),
# MediaPipe-Label kippt bei Kantensicht stabil (Pruefstand 2026-12-13: linke Hand 30 Bilder lang als rechte gestartet).
MONO_START = False
# s / m: so lange und so nah am letzten Ort darf eine verlorene Spur ueber nur ein Auge wieder aufgenommen werden (nur Lage, Live-Test 3).
# Bis 2026-12-20: 10 s und ueberall -> Hantelscheiben an der Wand (Vertrauen 0,9) holten die gesenkte Hand vor das Gesicht zurueck.
MERK_LAGE, MERK_NAH = 1.5, 0.35
MONO_TIEFE_SCHRITT = 0.015   # m je Bild: groesste Abstandsaenderung Kamera->Hand bei Ein-Augen-Nachfuehrung (~0,45 m/s)

def unsicher(px):
    """(21,2) Pixel eines Auges -> (21,) bool: Punkt am unteren/seitlichen Bildrand (unzuverlaessig)."""
    px = np.asarray(px)
    if geom.LOCH: n = geom.LOCH[3]; return (px < RAND_X).any(1) | (px > n - RAND_X).any(1)   # 640er Lochkamera: keine Fischaugen-Vignette unten
    return (px[:, 1] > RAND_Y) | (px[:, 0] < RAND_X) | (px[:, 0] > BILD - RAND_X) | (px[:, 1] < RAND_X)

FINGER_MASKE = np.ones(21, bool); FINGER_MASKE[[0, 1, 5, 9, 13, 17]] = False

class Euro:
    """One-Euro-Filter fuer (21,3): ruhig bei langsamer Hand, verzugsarm bei schneller."""
    def __init__(self, mc=0.5, beta=4.0, dc=1.0): self.mc, self.beta, self.dc, self.x, self.dx, self.t = mc, beta, dc, None, None, 0.0
    @staticmethod
    def a(c, dt): r = 2 * np.pi * c * dt; return r / (r + 1)
    def __call__(self, x, t):
        if self.x is None or t - self.t > HALTEN: self.x, self.dx, self.t = x, np.zeros_like(x), t; return x
        dt = max(t - self.t, 1e-3); self.t = t
        self.dx += self.a(self.dc, dt) * ((x - self.x) / dt - self.dx)
        c = self.mc + self.beta * np.linalg.norm(self.dx, axis=1, keepdims=True)
        self.x = self.x + self.a(c, dt) * (x - self.x); return self.x

def rotvec(a, b):
    """Drehvektor (rad) von b nach a fuer Quaternionen x,y,z,w (kleine Winkel)."""
    x1, y1, z1, w1 = a; x2, y2, z2, w2 = -b[0], -b[1], -b[2], b[3]
    v = 2 * np.array([w1*x2 + x1*w2 + y1*z2 - z1*y2, w1*y2 - x1*z2 + y1*w2 + z1*x2, w1*z2 + x1*y2 - y1*x2 + z1*w2])
    return v if w1*w2 - x1*x2 - y1*y2 - z1*z2 >= 0 else -v

def qmul(a, b):
    x1, y1, z1, w1 = a; x2, y2, z2, w2 = b
    return np.array([w1*x2 + x1*w2 + y1*z2 - z1*y2, w1*y2 - x1*z2 + y1*w2 + z1*x2, w1*z2 + x1*y2 - y1*x2 + z1*w2, w1*w2 - x1*x2 - y1*y2 - z1*z2])

def qexp(v):
    a = float(np.linalg.norm(v))
    return np.array([0, 0, 0, 1.0]) if a < 1e-12 else np.concatenate([v / a * np.sin(a / 2), [np.cos(a / 2)]])

class Adaptiv:
    """One-Euro-Variante fuer einen 3D-Wert (Position oder Drehvektor) mit
    - Rauschschaetzung aus der 2. Differenz der Messungen (gleichmaessige Bewegung faellt heraus),
    - Totzone der Geschwindigkeit in Hoehe des Rauschens (Rauschen oeffnet den Filter nicht),
    - Huber-Begrenzung der Abweichung (Einzelausreisser ziehen nicht),
    - staerkerer Glaettung bei hoeherem Rauschen (schraeger Blickwinkel, Bildrand),
    - folge=(Schwelle, Anteil): zwei grosse Abweichungen nacheinander in dieselbe Richtung sind echte Bewegung -> sofort nachziehen
      (Live-Test 2026-12-19: nach dem Anheben kroch die Hand ueber 6-8 Bilder aus 20-50 cm heran, weil die Begrenzung sie bremste)."""
    TOTZONE = 2.0      # Geschwindigkeits-Totzone in Rausch-Sigma
    def __init__(self, mc, beta, dc, sig_ref, folge=None, dim=3): self.mc, self.beta, self.dc, self.ref, self.folge, self.dim = mc, beta, dc, sig_ref, folge, dim; self.reset()
    def reset(self): self.v, self.d1, self.n2, self.e1 = np.zeros(self.dim), None, self.ref ** 2, None
    def schritt(self, e, d1, dt):
        """e = Messung - gefiltert, d1 = Messung - vorige Messung. -> (begrenzte Abweichung, Anteil a)"""
        sig = float(np.sqrt(self.n2))
        lim = 3.0 * sig + 2.0 * float(np.linalg.norm(self.v)) * dt
        ne = float(np.linalg.norm(e)); folgt = False
        if self.folge is not None:
            schw = max(self.folge[0], 2.5 * sig) if self.folge[0] < 1 else self.folge[0]; e1 = self.e1
            folgt = ne > schw and e1 is not None and float(np.linalg.norm(e1)) > 0.6 * schw and float(e @ e1) > 0.7 * ne * float(np.linalg.norm(e1))
            self.e1 = e.copy()
        if ne > lim > 0 and not folgt: e = e * (lim / ne)
        if self.d1 is not None: self.n2 += Euro.a(0.3, dt) * (min(float((d1 - self.d1) @ (d1 - self.d1)) / 6.0, 25 * self.ref ** 2) - self.n2)
        self.d1 = d1
        ad = Euro.a(self.dc, dt); self.v = self.v + ad * (e / dt - self.v)
        v_eff = max(0.0, float(np.linalg.norm(self.v)) - self.TOTZONE * sig / dt * np.sqrt(ad / (2 - ad)))
        mc = self.mc * float(np.clip((self.ref / max(sig, 1e-9)) ** 2, 0.1, 1.0))
        a = Euro.a(mc + self.beta * v_eff, dt)
        if folgt: a = max(a, self.folge[1]); self.e1 = e * (1 - a)
        return e, a

class FingerFilter:
    """Punkte relativ zur Hand: Handflaeche ruhig (Euro), jeder Finger fuer sich rauschbewusst (Adaptiv ueber seine Gelenke).
    Grund (Live-Test 2026-12-19): Zeigefinger und Daumen zuckten ohne Bewegung; ein gemeinsamer schneller Filter liess Rauschen durch."""
    DAUMEN = (0.5, 2.5, 2.0, 0.012, (0.05, 0.7))   # mc 0.3 -> 0.5: Daumenverzug 67 -> 50 ms, Zittern Median +20 % (gefuehrter Test 2026-12-22); kommt roh aus der Triangulation -> ruhiger; die Finger kommen schon ruhig aus fingerfit
    SICHT = (0.2, 0.8, 0.1)      # (unten, voll ab, kleinster Anteil)
    FINGER = [[2, 3, 4], [6, 7, 8], [10, 11, 12], [14, 15, 16], [18, 19, 20]]
    def __init__(self, *p): self.p = p; self.x, self.t = None, 0.0; self.flaeche = Euro(0.3, 1.0); self.f = [Adaptiv(*(p if k else self.DAUMEN), dim=9) for k in range(5)]
    def __call__(self, x, t, sicht=1.0):
        """sicht = |cos| zwischen Handflaeche und Blickrichtung (1 = flach zur Kamera, 0 = Kante). Nachtest 2026-12-19: bei Kantensicht
        zuckten die Finger ~10x so stark (P50 15-22 statt 1,4 Grad) -> dort nur langsam nachfuehren, grosse Spruenge nicht sofort uebernehmen."""
        x = np.asarray(x, float); u, o, k = self.SICHT; v = float(np.clip((sicht - u) / (o - u), k, 1.0))
        if self.x is None or t - self.t > HALTEN:
            self.x, self.t, self.roh = x.copy(), t, x.copy(); self.flaeche.x = None
            for a in self.f: a.reset()
            self.flaeche(x, t); return self.x
        dt = max(t - self.t, 1e-3); self.t = t; y = self.flaeche(x, t).copy()
        for a, idx in zip(self.f, self.FINGER):
            if v < 0.8: a.e1 = None                        # unsicher: kein sofortiges Nachziehen
            e, g = a.schritt((x[idx] - self.x[idx]).ravel(), (x[idx] - self.roh[idx]).ravel(), dt); g *= v
            y[idx] = self.x[idx] + g * e.reshape(3, 3)
        self.x, self.roh = y, x.copy(); return self.x

class HandFilter:
    """Zweistufig: Handgelenk-Pose (Position + Drehung) adaptiv geglaettet, Finger relativ zur Hand maessig.
    So verzoegert Armbewegung die Finger nicht und Fingerrauschen wackelt nicht die ganze Hand."""
    # 2026-12-13 nach Live-Test ("zucken und zittern"): ruhiger eingestellt, Mitschnitt: Ruck Lage -19 %, Drehung -22 %
    # 2026-12-14 Hand Lab ("zittert die ganze Zeit"): Mitschnitt 022021 Drehruck P90 1,97 -> 1,49 Grad, Fingerruck P90 6,1 -> 4,1 mm
    # 2026-12-19 Live-Test 5 (8 Mitschnitte): Lagefehler bei Bewegung 3,1 -> 2,2 cm, Fingerzucken P50 1,5 -> 0,6, P90 5,4 -> 4,1 Grad, Wiedereintritt P75 0,45 -> 0,14 s
    DREHT = (2.5, 4.0)      # rad/s: ab hier / voll gilt die Hand als drehend
    SPIEL_P, SPIEL_R = 0.002, 0.035                          # m, rad
    def __init__(self, rt, pos=(0.3, 6.0, 3.0, 0.004, (0.06, 0.85)), rot=(0.06, 0.1, 0.7, 0.08), fin=(0.5, 12.0, 3.0, 0.004, (0.05, 0.7))):
        self.rt = rt; self.ap, self.ar, self.ff = Adaptiv(*pos), Adaptiv(*rot), FingerFilter(*fin); self.q, self.t = None, 0.0; self.kipp = 0; self.lage_neu = False; self.unbestaetigt = False; self.fenster = deque(maxlen=5); self.auge = None
    def reset(self): self.q = None                     # Fingerfilter bleibt: Fingerlage springt beim Neustart der Pose nicht
    def reset_lage(self): self.lage_neu = True         # gleiche Hand, nur Lage neu verankern: Drehung bleibt gefiltert (kein Kippen)
    def __call__(self, P, now, maske=None, pose=None):
        """maske (21,) bool: unsichere Punkte (Bildrand) -> Fingerlage dort von der letzten guten Messung halten (kein Zucken)."""
        from retarget import m2q, q2m
        r = self.rt.pose(P) if pose is None else pose
        if r is None: return None
        p, R = r; loc = (P - p) @ R; q = m2q(R)
        if maske is not None and maske.any() and self.ff.x is not None and now - self.ff.t <= HALTEN:
            loc = loc.copy(); loc[maske] = self.ff.x[maske]
        sicht = 1.0
        if self.auge is not None:
            n = np.cross(P[5] - P[0], P[17] - P[0]); b = P[9] - self.auge; l = np.linalg.norm(n) * np.linalg.norm(b)
            if l > 1e-9: sicht = abs(float(n @ b)) / l
            # nur waehrend die Hand sich dreht: sonst bremst es echte Fingerbewegung (Abnahme: Einzelfinger 15 -> 19 Grad)
            dreht = float(np.clip((np.linalg.norm(self.ar.v) - self.DREHT[0]) / (self.DREHT[1] - self.DREHT[0]), 0, 1)); sicht = 1.0 - dreht * (1.0 - sicht)
        lf = self.ff(loc, now, sicht)
        if self.q is None or now - self.t > HALTEN:
            # Am Bildrand ist die Handflaechen-Drehung nicht messbar (Pruefstand: Rohdrehung dort 45-90 Grad daneben): dort nicht neu starten.
            # Eine laufende Spur darf in den Rand hinein (Drehung wird dann nur langsam nachgefuehrt), ein Neustart erst ausserhalb.
            if maske is not None and maske[[0, 1, 5, 9, 13, 17]].any(): self.q = None; return None
            # Neustart: erst zeigen, wenn das naechste Bild die Drehung bestaetigt (< NEU_DREH Grad) - ein einzelnes verrauschtes
            # Randbild darf nicht als neue Lage erscheinen (Pruefstand 2026-12-13: Wiedereintritt mit 88 Grad daneben)
            self.q, self.p, self.t, self.qr, self.pr, self.qok = q, p, now, q, p, q; self.ap.reset(); self.ar.reset(); self.kipp = 0; self.lage_neu = False; self.fenster.clear(); self.fenster.append(q.copy())
            self.unbestaetigt = True; return None
        if self.unbestaetigt:
            if np.degrees(np.linalg.norm(rotvec(q if q @ self.q >= 0 else -q, self.q))) > NEU_DREH or np.linalg.norm(p - self.p) > 0.06 + 4.0 * (now - self.t):   # schnelle Hand: 4 m/s erlaubt (Live-Test 3)
                self.q, self.p, self.t, self.qr, self.pr, self.qok = q, p, now, q, p, q; self.fenster.clear(); self.fenster.append(q.copy()); return None   # widerspricht: neu anfangen
            self.unbestaetigt = False
            qq = q if q @ self.q >= 0 else -q; self.q = (self.q + qq) / np.linalg.norm(self.q + qq)   # Start = Mittel beider Bilder (halbes Rauschen)
            self.p = (self.p + p) / 2; self.qr, self.pr, self.qok, self.t = q, p, self.q.copy(), now; self.fenster.append(q.copy())
            Rf = q2m(self.q); return self.p + lf @ Rf.T, (self.p.copy(), Rf)
        elif pose is not None:                               # kommt schon geglaettet und ohne Nachlauf aus handfit
            # (zweimal filtern: Drehung lief im Headset-Test 2026-12-20 130-195 ms hinterher)
            dt = max(now - self.t, 1e-3); q = q if q @ self.q >= 0 else -q; d1 = rotvec(q, self.qr); self.ar.v += Euro.a(0.7, dt) * (d1 / dt - self.ar.v)
            self.qr, self.pr, self.qok, self.t = q, p, q, now; self.lage_neu = False
            d = p - self.p; n = float(np.linalg.norm(d)); w = rotvec(q, self.q); m = float(np.linalg.norm(w))          # Spiel: Restzittern verschluckt, kein Nachlauf
            if n > self.SPIEL_P: self.p = self.p + d * (1 - self.SPIEL_P / n)
            if maske is not None and maske[[0, 1, 5, 9, 13, 17]].any(): w = w * 0.25; m *= 0.25   # Handflaeche am Rand: Drehung nicht messbar, nur langsam nachfuehren (Pruefstand)
            if m > self.SPIEL_R: self.q = qmul(qexp(w * (1 - self.SPIEL_R / m)), self.q); self.q /= np.linalg.norm(self.q)
        else:
            dt = max(now - self.t, 1e-3); self.t = now
            if q @ self.q < 0: q = -q
            # Ausreisser-Sperre: Rohdrehung > DREH_SPRUNG weg vom Medoid der letzten 5 Rohmessungen = Einzelfehler (Rand-Rauschen kippt die
            # Handflaeche, Pruefstand 2026-12-13) -> dieses Bild nur fuer die Lage nutzen. Der Medoid haelt 2 von 5 Ausreissern aus und
            # folgt echten schnellen Drehungen nach 3 Bildern; ein falscher Startwert kann sich so nicht festsetzen.
            self.fenster.append(q.copy())
            if len(self.fenster) >= 3:
                F_ = np.array([f if f @ q >= 0 else -f for f in self.fenster])
                D_ = np.abs(F_ @ F_.T).clip(0, 1); med = F_[np.argmax(D_.sum(1))]
                if np.degrees(2 * np.arccos(min(1.0, abs(float(med @ q))))) > DREH_SPRUNG: self.kipp += 1; q = self.q.copy()
            if self.lage_neu: self.p = self.pr = p; self.ap.reset(); self.lage_neu = False
            else: e, a = self.ap.schritt(p - self.p, p - self.pr, dt); self.pr = p; self.p = self.p + a * e
            d1 = rotvec(q, self.qr); self.qr = q
            e, a = self.ar.schritt(rotvec(q, self.q), d1, dt)
            if maske is not None and maske[[0, 1, 5, 9, 13, 17]].any(): a *= 0.25   # Handflaeche am Rand: Drehung nur langsam nachfuehren
            self.q = qmul(qexp(a * e), self.q); self.q /= np.linalg.norm(self.q)
        Rf = q2m(self.q); return self.p + lf @ Rf.T, (self.p.copy(), Rf)
def stereo(a, b):
    """Zwei Detektionen (Pixel, Auge 0 und 1) -> (3D-Punkte, Strahlabstand) oder None."""
    d0, o0, _ = geom.rays(0, a, False); d1, o1, _ = geom.rays(1, b, False)
    P, gaps, front = geom.tri(o0, d0, o1, d1)
    ok = front.all() and np.isfinite(P).all() and gaps.mean() < MAX_GAP
    ok = ok and DIST[0] < np.linalg.norm(P[0]) < DIST[1] and PALM[0] < np.linalg.norm(P[9] - P[0]) < PALM[1]
    return (P, gaps.mean()) if ok else None

_REF = {}
def haendigkeit(P):
    """3D-Form -> Beleg fuer 'rechte Hand' in [-1, 1] (> 0 rechts). Kabsch-Rest der Handflaechenpunkte gegen die linke und rechte
    Referenzhand: Spiegelbilder lassen sich nicht durch eine Drehung zur Deckung bringen. Unabhaengig von Kopf- und Weltlage."""
    if not _REF:
        from retarget import Retargeter, PALM_LM
        for s in ("left", "right"): rt = Retargeter(s); _REF[s] = rt.A - rt.mA
        _REF["idx"] = PALM_LM
    B = np.asarray(P)[_REF["idx"]]; B = B - B.mean(0); e = []
    for s in ("left", "right"):
        A = _REF[s]; U, S, Vt = np.linalg.svd(A.T @ B)
        R = Vt.T @ np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T)) or 1]) @ U.T
        e.append(float(np.linalg.norm(A @ R.T - B, axis=1).mean()))
    return float(np.clip((e[0] - e[1]) / 0.004, -1, 1))   # 4 mm Unterschied = voller Beleg

def beleg(la, lb, P, rand=False):
    """Beleg 'rechte Hand' aus beiden MediaPipe-Labels (je +-0,5) und der 3D-Haendigkeit (+-0,7). Bereich [-1,7; 1,7].
    rand=True (Handflaeche am Bildrand): Haendigkeit unbrauchbar (verzerrte Punkte, Messung 2026-12-12: +1,0 bei linker Hand)."""
    lab = lambda l: 0.5 if l == "Right" else -0.5 if l == "Left" else 0.0
    return lab(la) + lab(lb) + (0.0 if rand else 0.7 * haendigkeit(P))

def sicherer_beleg(la, lb, P, rand):
    """Seite gilt nur als sicher, wenn Labels UND 3D-Haendigkeit uebereinstimmen und die Hand nicht am Rand liegt
    (Labels allein kippen paarweise: Messung 1484 'RR' bei Haendigkeit -0,01)."""
    if rand or la != lb: return False
    h = haendigkeit(P); return abs(h) >= 0.5 and (h > 0) == (la == "Right")

BELEG_SICHER = 0.8     # ab hier entscheidet der Beleg die Seite, auch gegen die Spur (behebt einmal vertauschte Seiten)

HANDFLAECHE = [0, 1, 5, 9, 13, 17]
_S = np.diag([1.0, -1.0, -1.0])     # OpenVR-Kamera (y oben, -z vorn) <-> OpenCV-Kamera (y unten, z vorn)

def ueberlapp(a, b):
    """Anteil des Umrissrechtecks von Hand a (Pixel), der im Umrissrechteck von Hand b liegt."""
    lo = np.maximum(a.min(0), b.min(0)); hi = np.minimum(a.max(0), b.max(0))
    f = np.prod(np.clip(hi - lo, 0, None)); return float(f / max(np.prod(a.max(0) - a.min(0)), 1.0))
def mono(cam, px, prev, L0):
    """Nur ein Auge, Spur vorhanden: die zuletzt bekannte Handflaeche (starr, 6 Punkte) per PnP in die neuen Strahlen gelegt.
    Liefert Lage UND Tiefe auch bei verkuerzt gesehener Hand (Pruefstand 2026-12-13: Strahl+Groesse lag 8-18 cm daneben).
    None, wenn PnP nicht konvergiert oder die Handflaeche nicht passt (MediaPipe liefert bei schraeger Sicht gespiegelte Punkte)."""
    import cv2
    d, o, _ = geom.rays(cam, px, False); Rc = geom.T[cam][:, :3]
    dc = d @ Rc @ _S                                                    # Strahlen im OpenCV-Kamerarahmen
    if (dc[HANDFLAECHE, 2] < 0.1).any() or not np.isfinite(prev).all(): return None
    bild = dc[:, :2] / dc[:, 2:3]
    A = _S @ Rc.T; rv0, _ = cv2.Rodrigues(A); t0 = -(A @ o)
    try:
        ok, rv, tv = cv2.solvePnP(prev[HANDFLAECHE].astype(np.float64), bild[HANDFLAECHE].astype(np.float64), np.eye(3), None,
                                  rv0.copy(), t0.reshape(3, 1).copy(), True, cv2.SOLVEPNP_ITERATIVE)
    except cv2.error: ok = False
    if not ok: return None
    Rp, _ = cv2.Rodrigues(rv); Xc = prev @ Rp.T + tv.reshape(1, 3)
    if (Xc[HANDFLAECHE, 2] <= 0.05).any(): return None
    rest = np.linalg.norm(Xc[HANDFLAECHE, :2] / Xc[HANDFLAECHE, 2:3] - bild[HANDFLAECHE], axis=1)
    if np.median(rest) > 0.03: return None     # ~1,7 Grad: Handflaeche passt nicht (gespiegelte/geratene Punkte) -> lieber halten als falsch
    P = Xc @ _S @ Rc.T + o                                              # starr bewegte letzte Hand im Kopfraum
    # Tiefe aus einem Auge ist unsicher (teilverdeckte Hand wirkt kleiner -> rueckt weg, Pruefstand: 18 cm in 0,2 s):
    # Abstand zur Kamera je Bild hoechstens MONO_TIEFE_SCHRITT aendern; die Richtung (das, was man sieht) bleibt exakt.
    r_alt = float(np.linalg.norm(prev[0] - o)); r_neu = float(np.linalg.norm(P[0] - o))
    if r_neu > 1e-3 and abs(r_neu - r_alt) > MONO_TIEFE_SCHRITT:
        P = o + (P - o) * ((r_alt + np.sign(r_neu - r_alt) * MONO_TIEFE_SCHRITT) / r_neu)
    tt = np.einsum("ij,ij->i", P - o, d)                                # Finger: auf ihre Strahlen in der Tiefe der bewegten Hand
    Q = o + d * tt[:, None]; Q[HANDFLAECHE] = P[HANDFLAECHE]
    return Q if (tt > 0).all() else P

def mono_skala(cam, px, prev, L0):
    """Nur ein Auge: Strahlen aus dem Bild, Tiefe vom letzten Stereo-Ergebnis, Groesse auf die bekannte Handflaechenlaenge L0 geeicht."""
    d, o, _ = geom.rays(cam, px, False)
    t = np.einsum("ij,ij->i", prev - o, d)
    if not (t > 0).all(): return None
    P = o + d * t[:, None]; L = np.linalg.norm(P[9] - P[0])
    return o + (P - o) * float(np.clip(L0 / L, 0.7, 1.4)) if L > 1e-3 else None

def im_blick(cam, P):
    """Liegt die Handflaeche (Kopfraum) deutlich innerhalb des runden Bilds dieses Auges? Dann muesste die Erkennung sie dort auch sehen."""
    if geom.LOCH:
        X = (np.asarray(P)[HANDFLAECHE] - geom.T[cam][:, 3]) @ geom.T[cam][:, :3]
        if (X[:, 2] > -0.05).any(): return False
        p = geom.projiziere(cam, np.asarray(P)[HANDFLAECHE]); return bool(((p > 40) & (p < geom.LOCH[3] - 40)).all())
    c = geom.cal[str(cam)]; X = (np.asarray(P)[HANDFLAECHE] - geom.T[cam][:, 3]) @ geom.T[cam][:, :3]
    if (X[:, 2] > -0.05).any(): return False
    x, y = geom.distort(np.array(c["p"]), X[:, 0] / -X[:, 2], X[:, 1] / X[:, 2])
    return bool((np.hypot(x * c["fx"], y * c["fy"]) < 400).all() and (y * c["fy"] + c["cy"] < RAND_Y - 60).all())

class Tracker:
    def __init__(self, mc=0.5, beta=4.0):
        self.rts = [Retargeter("left"), Retargeter("right")]
        self.filt = [HandFilter(self.rts[0]), HandFilter(self.rts[1])]; self.klick = [False, False]; self.los = [0.0, 0.0]; self.abst = [deque(maxlen=60), deque(maxlen=60)]
        self.fit = [FingerFit(self.rts[0], False), FingerFit(self.rts[1], True)]; self.flaeche = [HandFit(self.rts[0]), HandFit(self.rts[1])]; self.zu = [0.0, 0.0]; self.verlauf = [deque(maxlen=10), deque(maxlen=10)]; self.fest = [None, None]; self.kipp = [None, None]; self.gleit = [None, None]; self.beide = [-1e9, -1e9]; self.gesehen = [0.0, 0.0]
        self.glatt = [None, None]; self.basis = [None, None]; self.gueltig = [0.0, 0.0]; self.palm = [None, None]; self.ausgabe = [None, None]
        self.Z = dict(stereo=0, mono=0, sprung=0, neu=0, rand=0, gehalten=0, mono_start=0)
        self.gegen = 0; self.gegen_nat = 0; self.gegen_t = -1e9; self.mono_lab = [[None, 0] for _ in range(4)]
        self.tausch, self.tausch_t = 0.0, 0.0
        self.mess = [None, None]; self.v = [np.zeros(3), np.zeros(3)]   # letzte Messung (Zeit, Handgelenk) und Geschwindigkeit je Seite
        self.nur_mono = [False, False]; self.verworfen = [0, 0]   # Spur zuletzt nur ueber Mono gestuetzt; Stereo-Sprungabweisungen in Folge   # Zaehler Gegenbeleg; je Auge (Label, Anzahl in Folge)

    def erwartet(self, s, now):
        """Wo das Handgelenk jetzt sein muesste: letzte Messung + Geschwindigkeit. Ohne das vertauschte schnelles Kreuzen die Haende,
        weil am Kreuzungspunkt die letzte Lage der einen Hand naeher an der anderen liegt."""
        if self.mess[s] is None or now - self.mess[s][0] > V_HOECHST_S: return self.glatt[s][0]
        n = float(np.linalg.norm(self.v[s])); k = float(np.clip((n - V_AB[0]) / (V_AB[1] - V_AB[0]), 0, 1))      # langsam: nur Messrauschen
        return self.mess[s][1] + k * self.v[s] * (now - self.mess[s][0])

    def merke(self, s, p, now):
        m = self.mess[s]
        if m is not None and 0 < now - m[0] < V_HOECHST_S:
            v = (p - m[1]) / (now - m[0]); n = float(np.linalg.norm(v)); v = v * min(1.0, V_MAX / max(n, 1e-9))
            self.v[s] = self.v[s] + V_ANTEIL * (v - self.v[s])
        else: self.v[s] = np.zeros(3)
        self.mess[s] = (now, np.array(p))

    def nimm(self, side, P, now, neu=False, maske=None, nur_lage=False, px=None, pose=None, ein_auge=False):
        """neu = Seite sicher belegt, Spur passt aber nicht (Spur war vertauscht): Filter neu starten statt als Sprung verwerfen."""
        gleiten = False
        if now <= self.gueltig[side]: return False      # Zeit nicht monoton: Messung verwerfen (Filter-dt waere unsinnig)
        Rt = getattr(self, "_Rt", None)
        if Rt is not None:
            h = (P[0] - Rt[1]) @ Rt[0]; vz = 1 if side == 1 else -1
            stetig = self.glatt[side] is not None and now - self.gueltig[side] < 0.1 and float(np.linalg.norm(P[0] - self.glatt[side][0])) < KREUZ_STETIG
            if not getattr(self, "kreuzen", False) and not stetig and vz * float(h[0]) < -SEITE_FEST: self.Z["seite_fest"] = self.Z.get("seite_fest", 0) + 1; return False
            if np.linalg.norm(h - np.array([vz * SCHULTER[0], SCHULTER[1], SCHULTER[2]])) > ARM_TOL * getattr(self, "armlaenge", ARM_STD):
                self.Z["reichweite"] = self.Z.get("reichweite", 0) + 1; return False
        if self.glatt[side] is not None and now - self.gueltig[side] < HALTEN and min(np.linalg.norm(P[0] - self.glatt[side][0]), np.linalg.norm(P[0] - self.erwartet(side, now))) > sprung_grenze(now - self.gueltig[side]):
            if not neu: self.Z["sprung"] += 1; return False
            (self.filt[side].reset_lage if nur_lage else self.filt[side].reset)(); self.Z["neu"] += 1; gleiten = True
        r = self.filt[side](P, now, maske, pose)
        if r is None: return False
        if maske is not None and maske.any(): self.Z["rand"] += 1
        g, pose = r; o = self.rts[side].run(g, pose)
        if o is None: return False
        a = self.ausgabe[side]
        if a is not None and now - self.gueltig[side] < KIPP[1] and np.trace(q2m(o["quat"]).T @ q2m(a["quat"])) < 1 + 2 * np.cos(np.radians(min(KIPP[0], KIPP_RATE[0] + KIPP_RATE[1] * (now - self.gueltig[side])))):
            self.kipp[side] = self.kipp[side] or now
            if now - self.kipp[side] < KIPP[2]: o = dict(a, pos=o["pos"]); self.Z["kipp"] = self.Z.get("kipp", 0) + 1
        else: self.kipp[side] = None
        neu = getattr(self, "grenzen", False)   # Schalter "grenzen" (Standard aus = Verhalten 37f06e3)
        if neu and Rt is not None and o.get("lm") is not None:
            o, _, hg = handgelenk(o, side, Rt[0], Rt[1], getattr(self, "armlaenge", ARM_STD))
            if hg: self.Z["handgelenk"] = self.Z.get("handgelenk", 0) + 1
            if a is not None and 0 < now - self.gueltig[side] < 0.1:
                o, dr = drehtempo(o, a, now - self.gueltig[side])
                if dr: self.Z["drehtempo"] = self.Z.get("drehtempo", 0) + 1
        # auch ohne Spur-Neustart: Lage springt nach Ein-Augen-Strecke auf Stereo zurueck (Test 2026-12-23: 12-14 cm in 17 ms, gleit nicht gesetzt)
        # v12 hoch/runter: Messung sprang waehrend eines laufenden Gleitens erneut -> Restversatz und Sprung kamen zusammen (14,6 cm). Daher gegen die Lage ohne Restversatz pruefen.
        gl = self.gleit[side]; rest = gl[0] * (1 - (now - gl[1]) / GLEIT_S) if gl is not None and now - gl[1] < GLEIT_S else 0.0
        if not neu and gl is not None and now - gl[1] < GLEIT_S: rest = None   # alt: kein neues Gleiten waehrend eines laufenden
        if a is not None and not gleiten and rest is not None and now - self.gueltig[side] < WIEDER_GLEIT and np.linalg.norm(np.asarray(o["pos"]) - (np.asarray(a["pos"]) - rest)) > 0.06: gleiten = True
        if gleiten and a is not None: self.gleit[side] = (np.asarray(a["pos"]) - np.asarray(o["pos"]), now)
        gl = self.gleit[side]
        if gl is not None and now - gl[1] < GLEIT_S: o = dict(o, pos=np.asarray(o["pos"]) + gl[0] * (1 - (now - gl[1]) / GLEIT_S))
        if nur_lage and a is not None:                  # Ein-Augen-Lage: Schritt begrenzen (Recherche 2026-12-22)
            b = np.asarray(a["pos"]); d = np.asarray(o["pos"]) - b; lim = (MONO_V_EIN if ein_auge else MONO_V) * (now - self.gueltig[side]); n = float(np.linalg.norm(d))
            if n > lim: o = dict(o, pos=b + d * lim / n)
        self.merke(side, P[0], now)
        self.pinch(side, o, px, now)
        self.glatt[side] = g; self.ausgabe[side] = o; self.gueltig[side] = now; self.basis[side] = np.asarray(o["pos"], float); return True

    def umsetzen(self, s, P):
        """Seitentausch bestaetigt: Spur sofort an die richtige Hand setzen. Der Filter-Neustart braucht ein zweites Bild; blieb die Spur
        so lange am alten Ort, waehlte das naechste Bild wieder die falsche Seite (Mitschnitt 2026-12-14_024253: 14 s vertauscht)."""
        self.glatt[s] = np.array(P); self.filt[s].reset(); self.flaeche[s].p = None; self.mess[s] = None; self.Z["umgesetzt"] = self.Z.get("umgesetzt", 0) + 1

    def pinch(self, s, o, px, now=0.0):
        """Daumen beruehrt Zeigefinger: 3D-Abstand ODER Bildabstand in beiden Augen (auf die Handflaeche normiert; in 3D liegen die Spitzen
        auch bei Beruehrung oft 3-8 cm auseinander). Ein Auge allein genuegt nicht: dort decken sich die Spitzen auch zufaellig.
        Zustand an einer Stelle mit Hysterese; vorher loeschte das ungenaue 3D-Mass den Bild-Pinch in jedem Bild (Headset-Test 2026-12-20)."""
        an, halt = o["pinch"] >= 0.86, o["pinch"] >= 0.66
        v = [3.0 * float(np.linalg.norm(p[4] - p[8])) / float(np.linalg.norm(p[9] - p[0])) for p in (px or ()) if np.linalg.norm(p[9] - p[0]) > 20]
        if len(v) == 2:
            o["p2d"] = min(v); m = sum(v) / 2; an = an or m < PINCH_AN or max(v) < PINCH_BEIDE; halt = (halt and m < 1.2) or m < PINCH_HALT
            ma = min(beugung(o["lm"], LM[f]) for f in (2, 3, 4)); h = self.abst[s]; h.append((now, m, ma))
            while h and now - h[0][0] > PINCH_FENSTER: h.popleft()
            if m < PINCH_ABSICHT and max(x[1] for x in h) - m >= PINCH_HUB and PINCH_ZEIGE[0] <= beugung(o["lm"], LM[1]) <= PINCH_ZEIGE[1] and \
               ma - min(x[2] for x in h) < PINCH_MITZU and \
               np.linalg.norm(np.subtract(o["lm"][4], o["lm"][8])) < PINCH_D3 * np.linalg.norm(np.subtract(o["lm"][9], o["lm"][0])): an = True
        else: self.abst[s].clear()
        # Faust: alle vier Langfinger eingerollt, der Daumen liegt nur darauf. Mitschnitte 2026-12-23: Fehlklicks min. Beugung 104-176
        # (26 von 28 ueber 100), echte Pinch-Klickbeginne hoechstens 95 (136 Stueck). Vorher nur Zeigefinger > 190: liess 19 Fehlklicks durch.
        if min(beugung(o["lm"], LM[f]) for f in (1, 2, 3, 4)) > PINCH_FAUST: an = False
        war = self.klick[s]
        if halt or not war: self.los[s] = now
        self.klick[s] = (halt or now - self.los[s] < PINCH_LOS_S) if war else an
        o["pinch"] = max(o["pinch"], 0.9) if self.klick[s] else min(o["pinch"], 0.8)
        self.zu[s] += 0.35 * (float(self.klick[s]) - self.zu[s])                                  # weich schliessen statt aufploppen
        o["zu"] = self.zu[s]
        bq = np.array(o["bone_quat"], float); b = [beugung(o["lm"], LM[f]) for f in (2, 3, 4)]; self.verlauf[s].append((bq[ANDERE].copy(), b))
        if self.klick[s] and not war: self.fest[s] = self.verlauf[s][0]
        elif not self.klick[s] and self.zu[s] < 0.05: self.fest[s] = None
        if self.fest[s] is not None and max(abs(x - y) for x, y in zip(b, self.fest[s][1])) < PINCH_FEST_GRAD:
            f = self.fest[s][0]; f = f * np.sign(np.sum(f * bq[ANDERE], axis=1, keepdims=True) + 1e-12); q = (1 - self.zu[s]) * bq[ANDERE] + self.zu[s] * f
            bq[ANDERE] = q / np.linalg.norm(q, axis=1, keepdims=True); o["bone_quat"] = bq
        if self.zu[s] > 0.05: o["bone_quat"] = self.rts[s].beruehre(o["bone_quat"], self.zu[s])

    def verdeckt(self, s, now, kopf):
        a = 1 - s
        if kopf is None or self.glatt[s] is None or self.glatt[a] is None or self.gueltig[a] < now - 1e-6: return False
        p, q = self.glatt[s][[0, 9]].mean(0) - kopf, self.glatt[a][[0, 9]].mean(0) - kopf
        return float(np.linalg.norm(np.cross(p, q))) / (float(np.linalg.norm(p)) * float(np.linalg.norm(q)) + 1e-9) < VERDECKT_WINKEL
    def am_rand(self, p, R, t):
        """Handgelenk nahe am Bildrand oder draussen in beiden unteren Kameras: die Hand verlaesst das Bild (sonst ist es nur ein Messaussetzer)."""
        P = ((np.asarray(p) - t) @ R)[None]; w = geom.LOCH[3] if geom.LOCH else 1016
        for e in (0, 1):                               # die oberen Kameras schauen seitlich weg und finden hier nichts
            q = geom.projiziere(e, P)[0]
            if np.isfinite(q).all() and (q > WEITER[2]).all() and (q < w - WEITER[2]).all(): return False
        return True
    def vorhersage(self, e, R, t, now):
        """Angezeigte Haende (bis 0,3 s alt) als Pixel im Auge e: dort sucht die Erkennung zuerst, wenn sie eine Hand verloren hat."""
        v = []
        for s, o in enumerate(self.ausgabe):
            if o is None or now - self.gueltig[s] > 0.3: continue
            P = geom.projiziere(e, (np.asarray(o["lm"]) @ q2m(o["quat"]).T + o["pos"] - t) @ R)
            if np.isfinite(P).all() and (P > 0).all() and (P < (geom.LOCH[3] if geom.LOCH else 1016)).all(): v.append(P)
        return v

    def update(self, found, now, R=None, t=None):
        """found[e] = [(Label, Pixel(21,2)), ...] je Auge; R (3x3), t (3): Kopf->Treiberraum zum Aufnahmezeitpunkt.
        Alles Weitere (Filter, Spuren, Ausgabe) laeuft im Treiberraum. -> [links, rechts] (dict oder None)"""
        R = np.eye(3) if R is None else np.asarray(R); t = np.zeros(3) if t is None else np.asarray(t)
        self._Rt = (R, t)
        for f in self.filt: f.auge = t                     # Blickpunkt (Kopf) fuer die Guete der Fingerpunkte
        cand = sorted(((r[1], i, j, r[0]) for i, (_, a) in enumerate(found[0]) for j, (_, b) in enumerate(found[1]) if (r := stereo(a, b))), key=lambda c: c[0])
        if len(cand) > 1:
            # Geisterhand (Live-Test 2026-12-19, 107 von 2219 Bildern): linke Hand im einen und rechte im anderen Auge ergaben den kleinsten
            # Strahlabstand, 12-20 cm vor dem Gesicht, und blockierten beide echten Paare. Erst moeglichst viele Paare, dann kleinster Abstand.
            zwei = [(a[0] + b[0], a, b) for n, a in enumerate(cand) for b in cand[n + 1:] if a[1] != b[1] and a[2] != b[2]]
            if zwei: _, a, b = min(zwei, key=lambda z: z[0]); cand = [a, b]
        used = [set() for _ in found]; paare = []; px_paar = []
        for gap, i, j, P in cand:
            if i in used[0] or j in used[1] or len(paare) == 2: continue
            # P im Kopfraum: Seitenlage (x) nur hier sinnvoll -- im Treiberraum haengt x von der Blickrichtung im Raum ab
            la, lb = found[0][i][0], found[1][j][0]; m = unsicher(found[0][i][1]) | unsicher(found[1][j][1])
            rand = bool(m[[0, 1, 5, 9, 13, 17]].any())
            used[0].add(i); used[1].add(j); px_paar.append((np.asarray(found[0][i][1]), np.asarray(found[1][j][1]))); paare.append((P @ R.T + t, la, lb, P, beleg(la, lb, P, rand), sicherer_beleg(la, lb, P, rand), m))
        fr = [self.glatt[s] is not None and now - self.gueltig[s] < HALTEN for s in (0, 1)]
        wo = [self.erwartet(s, now) if fr[s] else None for s in (0, 1)]
        d = lambda a, s: np.linalg.norm(paare[a][0][0] - wo[s])
        seiten, sicher = {}, {}
        widerspruch = False
        if len(paare) == 2:
            b = paare[1][4] - paare[0][4]                       # > 0: Paar 1 ist eher die rechte Hand
            spur = ((0, 1) if d(0, 0) + d(1, 1) <= d(1, 0) + d(0, 1) else (1, 0)) if all(fr) else None   # kleinste Gesamtbewegung
            # Beleg gegen die laufende Zuordnung ueber die Zeit sammeln. Sonst bleibt ein Tausch beim schnellen Kreuzen bestehen, weil selten
            # beide Haende im selben Bild sicher belegt sind (Mitschnitt 2026-12-19_183151: bis 0,3 s vertauscht, jedes Bild "spiegel").
            self.tausch *= float(np.exp(-max(0.0, now - self.tausch_t) / TAUSCH_TAU)); self.tausch_t = now
            if spur is not None: self.tausch = max(0.0, self.tausch + (-b if spur == (0, 1) else b))
            if spur is not None and self.tausch > TAUSCH_AB:
                l, r_ = spur[1], spur[0]; sicher = {0: True, 1: True}; self.tausch = 0.0; self.gegen_nat = 0
                self.umsetzen(0, paare[l][0]); self.umsetzen(1, paare[r_][0])
            elif abs(b) >= BELEG_SICHER and paare[0][5] and paare[1][5]:
                beleg_lr = (0, 1) if b > 0 else (1, 0)
                # Mitschnitt 2026-12-13_212527: 2,3 s vertauscht, weil uneindeutige Bilder den Zaehler BESTAETIGEN immer wieder loeschten.
                # Fuehrt der Beleg zur natuerlichen Anordnung (linke Hand links, Kopfraum), zaehlen auch Belege mit Luecken (< GEGEN_S).
                # Fuer ueberkreuzte Haende bleibt es streng (direkt hintereinander): MediaPipe-Labels kippen dort einzeln.
                if spur is not None and spur != beleg_lr and paare[beleg_lr[0]][3][0][0] < paare[beleg_lr[1]][3][0][0]:
                    self.gegen_nat = self.gegen_nat + 1 if now - self.gegen_t < GEGEN_S else 1; self.gegen_t = now
                else: self.gegen_nat = 0
                if spur is None or spur == beleg_lr or max(self.gegen + 1, self.gegen_nat) >= BESTAETIGEN:
                    l, r_ = beleg_lr; sicher = {0: True, 1: True}; self.gegen_nat = 0
                    if spur is not None and spur != beleg_lr: self.umsetzen(0, paare[l][0]); self.umsetzen(1, paare[r_][0])
                else: l, r_ = spur; widerspruch = True
            elif spur is not None: l, r_ = spur
            elif b != 0: l, r_ = (0, 1) if b > 0 else (1, 0)
            else: l, r_ = sorted(range(2), key=lambda k: paare[k][3][0][0])     # Kopfraum: kleineres x = links
            seiten = {l: 0, r_: 1}
        else:
            for k, (P, la, lb, Pk, bl, sb, _) in enumerate(paare):
                fresh = [s for s in (0, 1) if fr[s]]
                naechste = min(fresh, key=lambda s: d(k, s)) if fresh else None
                if naechste is not None and d(k, naechste) > sprung_grenze(now - self.gueltig[naechste]): naechste = None     # Spur zu weit weg: zaehlt nicht
                if abs(bl) >= BELEG_SICHER and sb:
                    s_b = 1 if bl > 0 else 0
                    if naechste is None or naechste == s_b or self.gegen + 1 >= BESTAETIGEN:
                        seiten[k] = s_b; sicher[k] = True
                        if naechste is not None and naechste != s_b: self.umsetzen(s_b, P)
                    else: seiten[k] = naechste; widerspruch = True
                elif naechste is not None: seiten[k] = naechste
                elif fresh and abs(bl) < BELEG_SICHER: seiten[k] = min(fresh, key=lambda s: d(k, s))
                elif bl != 0: seiten[k] = 1 if bl > 0 else 0
                else: seiten[k] = 0 if Pk[0][0] < 0 else 1
        self.gegen = self.gegen + 1 if widerspruch else 0
        done = set()
        for k, (P, _, _, _, _, _, m) in enumerate(paare):
            s = seiten[k]
            if s in done: continue
            # Gespiegelte Punktwolke (MediaPipe raet bei Kantensicht eine Spiegelhand, Pruefstand 2026-12-13): nie als diese Seite nehmen
            if not m[[0, 1, 5, 9, 13, 17]].any():
                h = haendigkeit(paare[k][3])
                if (h >= 0.5 and s == 0) or (h <= -0.5 and s == 1):
                    self.Z["spiegel"] = self.Z.get("spiegel", 0) + 1
                    # Live-Test 2026-12-13: rechte Hand oft so verworfen -> verschwand bei schneller Bewegung. Laufende Spur: Handgelenk-Lage
                    # trotzdem nutzen (letzte Handform dorthin verschoben), Drehung und Finger bleiben -> sichtbar, aber kein Kippen.
                    g = self.glatt[s]
                    # sicher belegte andere Hand (Labels + 3D-Form): Spur nicht dorthin ziehen (4-Kamera-Aufnahme 2026-12-23, Handwechsel am
                    # selben Ort: rechte Spur folgte 9 s lang der linken Hand, die linke Spur startete nie)
                    if g is not None and not paare[k][5] and now - self.gueltig[s] < HALTEN and np.linalg.norm(P[0] - g[0]) < sprung_grenze(now - self.gueltig[s]) \
                            and self.nimm(s, g + (P[0] - g[0]), now): self.Z["spiegel_lage"] = self.Z.get("spiegel_lage", 0) + 1; done.add(s)
                    continue
            # Stereo schlaegt eine nur per Mono gehaltene Spur (Mono-Tiefe kann wegdriften) und nach 2 abgewiesenen Stereo-Bildern
            neu = sicher.get(k, False) or self.nur_mono[s] or self.verworfen[s] >= 2
            strahlen = []
            for e in (0, 1): d_, o_, _ = geom.rays(e, px_paar[k][e], False); strahlen.append((d_ @ R.T, o_ @ R.T + t))
            f = self.flaeche[s](strahlen, now, P, m); pose = None if f is None else f[:2]
            if not self.nimm(s, self.fit[s](P, strahlen, now, m, pose, self.flaeche[s].groesse()), now, neu=neu, maske=m, nur_lage=not sicher.get(k, False), px=px_paar[k], pose=pose): self.verworfen[s] += 1
            else:
                self.verworfen[s] = 0; self.nur_mono[s] = False; self.beide[s] = now
                self.Z["stereo"] += 1; L = float(np.linalg.norm(P[9] - P[0])); self.palm[s] = L if self.palm[s] is None else 0.9 * self.palm[s] + 0.1 * L; done.add(s)
        for e in range(len(found)):              # Kamera 2/3 (obere, nur --kamera4): wie ein einzelnes Auge, Stereo nur aus 0/1
            frei = [(i, lab, px) for i, (lab, px) in enumerate(found[e]) if i not in used[e]]
            ml = self.mono_lab[e]
            if len(frei) == 1: ml[1] = ml[1] + 1 if ml[0] == frei[0][1] else 1; ml[0] = frei[0][1]
            else: ml[0], ml[1] = None, 0
            belegt = [np.asarray(found[e][i][1]) for i in used[e]]
            if e >= 2: belegt = [geom.projiziere(e, (self.glatt[s] - t) @ R) for s in done if self.glatt[s] is not None]   # schon gemessene Hand
            for i, lab, px in frei:
                # Doppelt erkannte Hand (MediaPipe meldet eine Hand zweimal, oft beim Ueberkreuzen): Handflaeche liegt auf einer schon
                # benutzten Erkennung -> nicht als die andere Hand nachfuehren (Pruefstand 2026-12-13: linke Spur sprang 19 cm auf die rechte Hand)
                if any(np.median(np.linalg.norm(np.asarray(px)[[0, 5, 9, 13, 17]] - b[[0, 5, 9, 13, 17]], axis=1)) < 60 for b in belegt): continue
                # Ueberdeckt von der anderen Hand (Handflaechen-Mitte liegt in deren Umriss): MediaPipe raet hier, Ein-Augen-Lage driftet
                # zur anderen Hand (Pruefstand: 14 cm). Dann lieber halten als falsch zeigen.
                verdeckt = any(ueberlapp(np.asarray(px), b) > 0.2 for b in belegt)
                best = None; m = unsicher(px); d_, o_, _ = geom.rays(e, px, False); strahl = [(d_ @ R.T, o_ @ R.T + t)]
                for s in (0, 1):
                    if s in done or self.glatt[s] is None: continue
                    alter = now - self.gueltig[s]
                    if alter > HALTEN: continue     # Mono nur fuer frische Spur: nach Pause liefert PnP die Spiegelloesung (Pruefstand: 111 Grad, 17 cm)
                    if lab == ("Right" if s == 0 else "Left"): continue        # Label widerspricht der Seite: nicht nachfuehren
                    if alter > HALTEN and lab != ("Left" if s == 0 else "Right"): continue   # alte Spur: Label muss passen
                    andere = 1 - s
                    h = copy.copy(self.flaeche[s]); f = h(strahl, now, maske=m)      # starres Handmodell mit Vorhersage: ein Auge genuegt
                    if f is None or f[2] > (EIN_AUGE_FEHLER / 2 if verdeckt else EIN_AUGE_FEHLER) or self.filt[s].ff.x is None: continue
                    P = f[0] + self.filt[s].ff.x @ f[1].T
                    if now - self.beide[s] > NUR_EIN_AUGE and any(im_blick(o, (P - t) @ R) for o in (0, 1) if o != e): continue
                    if self.glatt[andere] is not None and now - self.gueltig[andere] < HALTEN and np.linalg.norm(P[0] - self.glatt[andere][0]) < 0.10: continue   # das ist die andere Hand
                    grenze = min(0.1 + 2.0 * alter, 0.3)     # Live-Test 3: schnelle Hand (bis 2 m/s ueber die Luecke) nicht verwerfen
                    dist = np.linalg.norm(P[0] - self.glatt[s][0])
                    if dist < grenze and (best is None or dist < best[0]): best = (dist, s, P, h, f[:2])
                if best and self.nimm(best[1], self.fit[best[1]](best[2], strahl, now, m, best[4], best[3].groesse()), now, maske=m, nur_lage=True, pose=best[4], ein_auge=True): self.flaeche[best[1]] = best[3]; self.Z["mono"] += 1; done.add(best[1]); self.nur_mono[best[1]] = True; continue
                # Live-Test 3 (2026-12-13): nach schneller Bewegung sieht oft nur EIN Auge die Hand (bis 54 Bilder am Stueck) - die Spur ist
                # dann aelter als HALTEN und kam nie wieder ("Hand erst nach Herausnehmen wieder da"). Jetzt: Label stabil (3 Bilder), Spur
                # juenger als MERK -> nur die Lage aus diesem Auge (Tiefe ueber die bekannte Handgroesse), Drehung und Finger bleiben von
                # der letzten Messung. Keine PnP-Drehung (die liefert nach Pausen die Spiegelloesung), daher kein Kippen.
                if verdeckt: continue
                s = 0 if lab == "Left" else 1 if lab == "Right" else None
                eindeutig = (len(frei) == 1 and ml[1] >= 3) or (len(frei) == 2 and frei[0][1] != frei[1][1])   # Label stabil bzw. 2 Haende, 2 Labels
                if s is not None and s not in done and self.glatt[s] is not None and HALTEN < now - self.gueltig[s] <= MERK_LAGE and eindeutig:
                    P = mono_skala(e, px, (self.glatt[s] - t) @ R, self.palm[s] or PALM_STD)
                    if P is not None and not (now - self.beide[s] > NUR_EIN_AUGE and any(im_blick(o, P) for o in (0, 1) if o != e)):
                        P = P @ R.T + t; g = self.glatt[s]; andere = 1 - s
                        if np.linalg.norm(P[0] - g[0]) < MERK_NAH and not (self.glatt[andere] is not None and now - self.gueltig[andere] < HALTEN and np.linalg.norm(P[0] - self.glatt[andere][0]) < 0.08) \
                                and self.nimm(s, g + (P[0] - g[0]), now, neu=True, nur_lage=True, ein_auge=True):
                            self.Z["mono_lage"] = self.Z.get("mono_lage", 0) + 1; done.add(s); self.nur_mono[s] = True; continue
                # Start nur ueber ein Auge (Hand nie oder lange nicht in beiden Augen): Label stabil, Seite frei, Tiefe ueber Handgroesse
                s = 0 if lab == "Left" else 1 if lab == "Right" else None
                if not MONO_START or s is None or s in done or len(frei) != 1 or ml[1] < 5: continue
                if self.glatt[s] is not None and now - self.gueltig[s] <= MERK: continue
                andere = 1 - s
                L0 = self.palm[s] or self.palm[andere] or PALM_STD
                d_, o_, _ = geom.rays(e, px, False); P = o_ + d_ * 0.4
                P = mono_skala(e, px, P, L0)
                if P is None: continue
                P = P @ R.T + t
                if self.glatt[andere] is not None and now - self.gueltig[andere] < HALTEN and np.linalg.norm(P[0] - self.glatt[andere][0]) < 0.08: continue
                if self.nimm(s, P, now, neu=True, maske=m): self.Z["mono"] += 1; self.Z["mono_start"] += 1; done.add(s); self.nur_mono[s] = True
        for s in (0, 1):
            # Noch irgendwo eine nicht zugeordnete Hand im Bild? Dann ist diese hier wohl nur kurz nicht messbar -> laenger halten
            if max(len(f) for f in found) > int(self.gueltig[1 - s] >= now) and now - self.beide[s] < NUR_EIN_AUGE: self.gesehen[s] = now
            # Verdeckt (Headset-Test 2026-12-20, Kreuzen: "immer die untere Hand verschwindet"): die andere Hand ist frisch gemessen und liegt
            # vom Kopf aus gesehen vor dieser -> die Erkennung sieht nur eine Hand. Dann stehen lassen statt nach LEER_AUSGABE loeschen.
            elif self.verdeckt(s, now, t): self.gesehen[s] = now; self.Z["verdeckt"] = self.Z.get("verdeckt", 0) + 1
            # Nutzertest 2026-12-24: Haende blieben beim Verlassen des Bildes stehen -> Bewegung abklingend weiterfuehren, innerhalb der Armlaenge
            if self.ausgabe[s] is not None and self.basis[s] is not None and 0 < now - self.gueltig[s] < WEITER[0] and self.mess[s] is not None and t is not None and self.am_rand(self.basis[s], R, t):
                v = self.v[s]; n = float(np.linalg.norm(v)); k = float(np.clip((n - V_AB[0]) / (V_AB[1] - V_AB[0]), 0, 1))
                d = k * v * WEITER[1] * (1 - np.exp(-(now - self.gueltig[s]) / WEITER[1])); m = float(np.linalg.norm(d))
                p = self.basis[s] + d * min(1.0, WEITER[3] / max(m, 1e-9))
                if t is not None:
                    sh = np.array([(1 if s == 1 else -1) * SCHULTER[0], SCHULTER[1], SCHULTER[2]]); h = (p - t) @ R - sh; m = float(np.linalg.norm(h)); lim = ARM_TOL * getattr(self, "armlaenge", ARM_STD)
                    if m > lim: p = (sh + h * lim / m) @ R.T + t
                self.ausgabe[s] = dict(self.ausgabe[s], pos=p)
            if self.ausgabe[s] is not None and (now - self.gueltig[s] > HALTEN_AUSGABE or (now - self.gueltig[s] > LEER_AUSGABE and now - self.gesehen[s] > LEER_AUSGABE)):
                self.ausgabe[s] = None; self.klick[s] = False; self.zu[s] = 0.0
        return list(self.ausgabe)

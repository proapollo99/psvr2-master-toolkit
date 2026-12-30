"""Modus/Aussehen (einstellungen.json), Controller-am-Handgelenk-Kalibrierung und Umschaltgeste.
Alle Eingaben (Datei, Messwerte) gelten als nicht vertrauenswuerdig: geprueft, sonst Standardwerte."""
import json, os, time, numpy as np
from retarget import q2m, m2q

HIER = os.path.dirname(os.path.abspath(__file__))
DATEI = os.path.join(HIER, "einstellungen.json")
MODI = ("haende", "controller")
AUSSEHEN = ("quest3", "hell", "dunkel", "controller", "unsichtbar")   # Reihenfolge = Kennzahl im Feed (Treiber kennt dieselbe Liste)
STANDARD = {"modus": "haende", "aussehen": "quest3", "geste": True, "armlaenge": 0.60, "kreuzen": False, "finger": "voll", "grenzen": False}
FINGER = ("sicher", "voll")          # voll: jedes Gelenk (Standard seit 30.12.); sicher: Daumen/Zeige/3er-Gruppe als Schalter (fingersicher.py)
ARM_MIN, ARM_MAX = 0.45, 0.90       # m Schulter -> Handgelenk

def lade(pfad=DATEI):
    """-> gepruefte Einstellungen (unbekannte Schluessel/Werte werden verworfen, Fehler -> Standard)."""
    e = dict(STANDARD)
    try:
        if os.path.getsize(pfad) > 4096: return e
        with open(pfad, encoding="utf-8") as f: d = json.load(f)
    except Exception: return e                        # auch RecursionError (tief verschachteltes JSON) u. a.
    if not isinstance(d, dict): return e
    if d.get("modus") in MODI: e["modus"] = d["modus"]
    if d.get("aussehen") in AUSSEHEN: e["aussehen"] = d["aussehen"]
    if d.get("finger") in FINGER: e["finger"] = d["finger"]
    if isinstance(d.get("geste"), bool): e["geste"] = d["geste"]
    if isinstance(d.get("kreuzen"), bool): e["kreuzen"] = d["kreuzen"]
    if isinstance(d.get("grenzen"), bool): e["grenzen"] = d["grenzen"]   # True: Neuerungen 30.12. (Handgelenk-Grenzen, Drehtempo, Folgesprung-Gleiten, Pinch-Kuppen)   # True: alte Seitenwahl, Haende duerfen ueberkreuzen
    a = d.get("armlaenge")
    if isinstance(a, (int, float)) and not isinstance(a, bool) and ARM_MIN <= a <= ARM_MAX: e["armlaenge"] = float(a)
    return e

def speichere(e, pfad=DATEI):
    """Atomar schreiben (temporaere Datei + Ersetzen), damit der Dienst nie eine halbe Datei liest."""
    e = {k: e[k] for k in STANDARD}
    assert e["modus"] in MODI and e["aussehen"] in AUSSEHEN and isinstance(e["geste"], bool) and ARM_MIN <= e["armlaenge"] <= ARM_MAX and isinstance(e["kreuzen"], bool) and isinstance(e["grenzen"], bool)
    tmp = pfad + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f: json.dump(e, f, indent=2)
    os.replace(tmp, pfad)

class Beobachter:
    """Liest einstellungen.json neu, sobald sich Aenderungszeit/Groesse aendern (hoechstens alle 0,5 s)."""
    def __init__(self, pfad=DATEI): self.pfad, self.sig, self.t, self.e = pfad, None, 0.0, lade(pfad)
    def aktuell(self):
        now = time.monotonic()
        if now - self.t >= 0.5:
            self.t = now
            try: st = os.stat(self.pfad); sig = (st.st_mtime_ns, st.st_size)
            except OSError: sig = None
            if sig != self.sig: self.sig = sig; self.e = lade(self.pfad)
        return self.e
    def setze(self, e):
        """Eigene Aenderung sofort uebernehmen (kein Zurueckspringen bis zum naechsten Dateivergleich)."""
        self.e = dict(e); self.t = time.monotonic()
        try: st = os.stat(self.pfad); self.sig = (st.st_mtime_ns, st.st_size)
        except OSError: self.sig = None

class ControllerKalib:
    """Lernt die Lage des Handgelenks im Controllerraum (Controller am Handgelenk oder in der Hand) aus Kamera-Messungen.
    Start robust (Headset-Test 2026-12-12: rechte Kopplung lernte 25-30 cm Versatz zu einem nicht gehaltenen Controller):
    - Versatz hoechstens MAX_VERSATZ, erste BEREIT Messungen ueber den Median gefiltert (Ausreisser > 3 cm / > 15 Grad fliegen raus),
    - bereit erst, wenn der Controller dabei mindestens MIN_WEG bewegt wurde und der Versatz gleich blieb (Hand und Controller
      bewegen sich gemeinsam; ein liegender Controller neben einer ruhigen Hand koppelt nicht).
    Loesen: Kamerahand dauerhaft > WEG_M neben der gekoppelten Pose, oder Controller liegt RUHE_S still, ohne dass die Kamera
    die Hand in dieser Zeit am Controller bestaetigt hat (Controller abgelegt, Hand ausserhalb des Bildes)."""
    BEREIT = 20
    MAX_VERSATZ, MIN_WEG = 0.18, 0.10
    WEG_M, WEG_BILDER = 0.08, 8      # gekoppelte Pose so weit / so oft hintereinander neben der Kamerahand -> Kopplung loesen
    RUHE_S, RUHE_M = 3.0, 0.02        # Controller so lange / innerhalb so weniger Meter still + keine Kamerabestaetigung -> loesen
    def __init__(self):
        self.n, self.pm, self.qm, self.finger, self.abgelehnt, self.weg = 0, np.zeros(3), np.array([0, 0, 0, 1.0]), None, 0, 0
        self.puffer = []; self.t_bestaetigt = None; self.ruhe = None    # ruhe = (Position, Zeit) seit der Controller still liegt
    @property
    def bereit(self): return self.n >= self.BEREIT
    def _loesen(self): f = self.finger; self.__init__(); self.finger = f; return True
    def abweichung(self, Rc, pc, o, now=None):
        """Frische Kamerahand o gegen gekoppelte Pose pruefen. Liegt der Controller dauerhaft woanders (abgelegt, abgeschnallt),
        wird die Kopplung sofort geloest (statt die Hand ~1 s am Controller zu zeigen). -> True, wenn geloest."""
        if o is None or not self.bereit: return False
        d = float(np.linalg.norm(np.asarray(pc) + np.asarray(Rc) @ self.pm - np.asarray(o["pos"])))
        self.weg = self.weg + 1 if not np.isfinite(d) or d > self.WEG_M else 0
        if np.isfinite(d) and d <= self.WEG_M * 0.5 and now is not None: self.t_bestaetigt = now
        if self.weg >= self.WEG_BILDER: return self._loesen()
        return False
    def ruhe_pruefen(self, pc, now):
        """Jedes Bild mit gueltiger Controllerpose aufrufen. -> True, wenn die Kopplung wegen Stillliegen geloest wurde."""
        if not self.bereit: return False
        pc = np.asarray(pc, float)
        if self.ruhe is None or np.linalg.norm(pc - self.ruhe[0]) > self.RUHE_M: self.ruhe = (pc, now); return False
        if self.t_bestaetigt is None: self.t_bestaetigt = self.ruhe[1]
        if now - self.ruhe[1] >= self.RUHE_S and now - self.t_bestaetigt >= self.RUHE_S: return self._loesen()
        return False
    def lerne(self, Rc, pc, o, _Rk=None, now=None, auto=True):
        """auto=True (Hand-Modus, automatische Kopplung): Controller muss sich beim Lernen bewegen. auto=False (Controller-Modus,
        Nutzer hat die Controller bewusst angeschnallt): ruhiges Lernen genuegt."""
        if o is None: return
        self.finger = o
        R = np.asarray(Rc); pc = np.asarray(pc, float); pm = R.T @ (np.asarray(o["pos"]) - pc); qm = m2q(R.T @ q2m(o["quat"]))
        if not (np.isfinite(pm).all() and np.isfinite(qm).all()) or np.linalg.norm(pm) > self.MAX_VERSATZ: return
        if not self.bereit:                                              # Start: Puffer, Median, Bewegung des Controllers
            self.puffer.append((pm, qm, pc)); self.puffer = self.puffer[-2 * self.BEREIT:]
            if len(self.puffer) < self.BEREIT: return
            P = np.array([b[0] for b in self.puffer]); med = np.median(P, 0)
            Q = np.array([b[1] if b[1] @ self.puffer[0][1] >= 0 else -b[1] for b in self.puffer]); qmed = Q.mean(0); qmed /= np.linalg.norm(qmed)
            ang = np.degrees(2 * np.arccos(np.clip(np.abs(Q @ qmed), 0, 1)))
            gut = (np.linalg.norm(P - med, axis=1) <= 0.03) & (ang <= 15)
            C = np.array([b[2] for b in self.puffer])[gut]
            weg = float(np.max(np.linalg.norm(C[:, None] - C[None], axis=2))) if len(C) > 1 else 0.0
            if gut.sum() >= int(0.75 * self.BEREIT) and (weg >= self.MIN_WEG or not auto):
                q = Q[gut].mean(0); self.pm = P[gut].mean(0); self.qm = q / np.linalg.norm(q); self.n = max(self.BEREIT, int(gut.sum())); self.puffer = []
                if now is not None: self.t_bestaetigt = now
            return
        if qm @ self.qm < 0: qm = -qm
        ang = np.degrees(2 * np.arccos(np.clip(abs(qm @ self.qm), 0, 1)))
        if np.linalg.norm(pm - self.pm) > 0.03 or ang > 15:
            self.abgelehnt += 1
            if self.abgelehnt >= 60: self._loesen()                     # Controller umgeschnallt: neu lernen
            return
        self.abgelehnt = 0
        a = 1.0 / (self.n + 1) if self.n < 100 else 0.01
        self.pm = self.pm + a * (pm - self.pm); q = self.qm + a * (qm - self.qm)
        self.qm = q / np.linalg.norm(q); self.n += 1

# Gehaltener Controller ohne Kamerahand (2026-12-19): in allen Mitschnitten hat ControllerKalib nie gekoppelt, weil die Kamera eine Hand im
# Controller-Ring nicht erkennt -> beim Greifen des Controllers verschwand die Hand. Die Griffpose steht aber in Sonys Rendermodell
# (playstation_vr2_sense_*.json, "openxr_grip"). OpenXR: -Z = kleiner Finger -> Zeigefinger, X = Handflaechennormale (links aus der
# Handflaeche heraus, rechts hinein), Ursprung = Handflaechenmitte. Gegenprobe Mitschnitt 2026-12-14_023644: siehe test_griff.
GRIFF_T, GRIFF_RX, GRIFF_VOR = (0.007, -0.00182941, 0.1019482), 20.6, 0.01   # links (rechts: x gespiegelt); m, Grad, m Griffachse vor Handflaeche
def griff_versatz(s):
    """s 0 links / 1 rechts -> (pm, qm): Handgelenk im Controllerraum bei normal gehaltenem Sense-Controller."""
    from handposen import ref
    P = ref(("left", "right")[s]).Pr; u = lambda v: v / np.linalg.norm(v)
    f = u(P[12] - P[1]); a = P[7] - P[22]; a = u(a - f * (a @ f)); n = np.cross(f, a) * (-1 if s == 1 else 1)   # Finger, quer, Handflaechenrichtung
    G = np.stack([[1.0 if s == 0 else -1.0, 0, 0], [0, -1.0, 0], [0, 0, -1.0]], 1); w = np.radians(GRIFF_RX)
    Rx = np.array([[1, 0, 0], [0, np.cos(w), -np.sin(w)], [0, np.sin(w), np.cos(w)]])
    R = Rx @ G @ np.stack([n, f, a], 1).T; t = np.array(GRIFF_T) * [1 if s == 0 else -1, 1, 1]
    return t - R @ (P[[1, 7, 12, 17, 22]].mean(0) + n * GRIFF_VOR - P[1]), m2q(R)

class Griff:
    """Controller wird bewegt und die Kamera sieht die Hand nicht -> Hand in Griffhaltung am Controller zeigen.
    An: > START_M Weg innerhalb 1 s; aus: RUHE_S lang weniger als RUHE_M bewegt (abgelegt)."""
    START_M, RUHE_M, RUHE_S, KAMERA_S = 0.05, 0.002, 3.0, 0.15
    # RUHE_M (Headset-Test 2026-12-23): ruhig gehalten bewegt sich der Controller je Sekunde mind. 3,7 mm, abgelegt 0,0 mm. Mit 1 cm
    # galt ruhiges Halten als abgelegt -> Wechsel auf die wackelnde Kamerahand (Zittern 12 mm statt 0,3 mm je Bild)
    def __init__(self, s):
        from handposen import beuge, ref
        seite = ("left", "right")[s]; self.pm, self.qm = griff_versatz(s)
        self.o = dict(ref(seite).run(beuge(seite, [(0.3, 0.4, 0.3), (0.7, 0.8, 0.5)] + [(1.1, 1.2, 0.7)] * 3)), pinch=0.0, grip=0.0)
        self.an, self.weg, self.ruhe, self.t_kamera = False, [], None, -1e9
    def update(self, pc, kamera, now):
        """pc = Controllerposition oder None, kamera = Hand frisch gesehen. -> True: Griffhand zeigen."""
        if kamera: self.t_kamera = now
        if pc is None or not np.isfinite(pc).all(): self.an, self.weg, self.ruhe = False, [], None; return False
        pc = np.asarray(pc, float); self.weg = [w for w in self.weg if now - w[0] <= 1.0] + [(now, pc)]
        if self.ruhe is None or np.linalg.norm(pc - self.ruhe[1]) > self.RUHE_M: self.ruhe = (now, pc)
        if not self.an: self.an = max(np.linalg.norm(pc - w[1]) for w in self.weg) > self.START_M
        elif now - self.ruhe[0] > self.RUHE_S: self.an = False; self.weg = []
        return self.an and now - self.t_kamera > self.KAMERA_S

class Gehalten:
    """Controller-Test 2026-12-22: Hand steckte im Controller (freie Kamerahand, keine Kopplung, Griff nach 3 s Ruhe aus).
    Gehalten = Controller bewegt (Griff an) oder in den letzten HALTE_S eine Taste/Touchflaeche beruehrt. Kameranaehe taugt nicht:
    ruhige Hand neben abgelegtem Controller (Headset-Test 2026-12-12) sieht genauso aus."""
    HALTE_S = 2.0
    def __init__(self): self.t_touch = -1e9
    def update(self, pc, beruehrt, griff_an, now):
        if pc is None or not np.isfinite(pc).all(): self.t_touch = -1e9; return False
        if beruehrt: self.t_touch = now
        return griff_an or now - self.t_touch < self.HALTE_S

class Vorrang:
    """Wer bekommt in SteamVR die Handrolle? Nachtest 2026-12-19: eingeschaltete, weggelegte Controller behielten sie, das Spiel zeigte die
    Haende am Ablageort, obwohl die Kamera beide Haende sah. -> True: Kamerahand (Controller liegt woanders), False: Controller.
    An: Kamerahand AN_S lang weiter als FERN vom Controller. Aus: Hand wieder nah am Controller oder Controller ohne sichtbare Hand bewegt."""
    FERN, NAH, AN_S, AUS_S, WEG_M = 0.35, 0.25, 0.5, 0.2, 0.10
    def __init__(self): self.an, self.t_fern, self.t_nah, self.weg, self.t_hand = False, None, None, [], -1e9
    def update(self, pc, hand, now):
        """pc = Controllerposition oder None (aus/nicht verfolgt), hand = Position der frisch gesehenen Kamerahand oder None."""
        if pc is None or not np.isfinite(pc).all(): self.__init__(); return False
        pc = np.asarray(pc, float); self.weg = [w for w in self.weg if now - w[0] <= 1.0] + [(now, pc)]
        if hand is not None:
            self.t_hand = now; d = float(np.linalg.norm(np.asarray(hand) - pc))
            self.t_fern = (self.t_fern or now) if d > self.FERN else None
            self.t_nah = (self.t_nah or now) if d < self.NAH else None
            if not self.an and self.t_fern is not None and now - self.t_fern >= self.AN_S: self.an = True
            elif self.an and self.t_nah is not None and now - self.t_nah >= self.AUS_S: self.an = False
        else:
            if now - self.t_hand > 0.3: self.t_fern = self.t_nah = None
            if self.an and now - self.t_hand > 0.3 and max(np.linalg.norm(pc - w[1]) for w in self.weg) > self.WEG_M: self.an = False
        return self.an

def verknuepfe(Rc, pc, kal, o):
    """Controller-Modus: Handpose = Controllerpose * gelernter Versatz; Finger aus der Kamera (o) oder zuletzt bekannt.
    Gleiche Rechnung wie im Treiber (pos = pc + Rc*pm, q = qc*qm). Ohne fertige Kalibrierung: reine Kamerapose."""
    if not kal.bereit or Rc is None: return o
    f = o if o is not None else kal.finger
    if f is None: return None
    pos = np.asarray(pc) + np.asarray(Rc) @ kal.pm; quat = m2q(np.asarray(Rc) @ q2m(kal.qm))
    r = dict(f, pos=pos, quat=quat)
    if o is None: r["pinch"], r["grip"] = 0.0, 0.0     # ohne Kamerabild keine Tasten halten
    return r

class Gesten:
    """Umschaltgeste: linker Daumen an kleinen Finger, 1,5 s halten. Danach erst wieder nach Loslassen + 3 s Pause."""
    HALTEN, PAUSE, NAH, FERN = 1.5, 3.0, 0.025, 0.045
    LUECKE = 0.2       # s: so lange darf die Hand fehlen, ohne dass die Geste von vorn beginnt (einzelne verlorene Kamerabilder)
    def __init__(self): self.seit, self.gesperrt, self.letzt, self.gesehen = None, False, -1e9, -1e9
    def update(self, o, t):
        """o = Ausgabe der linken Hand (mit 'lm', Ruheraum-Landmarks) oder None. -> True genau einmal beim Ausloesen."""
        if o is None or "lm" not in o:
            if t - self.gesehen > self.LUECKE: self.seit = None
            return False
        if t - self.gesehen > self.LUECKE: self.seit = None
        self.gesehen = t
        L = np.asarray(o["lm"]); d = np.linalg.norm(L[4] - L[20]); di = np.linalg.norm(L[4] - L[8])
        if d > self.FERN: self.gesperrt = False
        if d < self.NAH and di > self.FERN and not self.gesperrt and t - self.letzt > self.PAUSE:
            if self.seit is None: self.seit = t
            if t - self.seit >= self.HALTEN:
                self.seit, self.gesperrt, self.letzt = None, True, t; return True
        else: self.seit = None
        return False

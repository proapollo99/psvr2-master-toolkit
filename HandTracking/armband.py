"""Armband-Marker (2026-12-14): je Arm ein Band mit 4 ArUco-Markern (DICT_4X4_50), Kantenlaenge MARKER_M.
Links IDs 0-3, rechts IDs 10-13. Die PSVR2-Kameras sind schwarz-weiss -> gedruckte Schwarz-Weiss-Marker statt Farbe.

Ablauf je Bild: erkenne() je Auge -> Ecken in Augen-Pixeln; marker_posen() trianguliert die Ecken, die beide Augen sehen
(geom.rays/tri, gleicher Kopfraum wie die Handpunkte) und liefert je Marker Mittelpunkt + Drehung (x = rechte Kante,
y = Markeroberkante = Richtung Hand, z = Normale nach aussen). Die feste Lage Marker -> Hand lernt MarkerKalib online,
solange MediaPipe die Hand sicher sieht; danach traegt der Marker Lage und Drehung allein (z.B. Faust gedreht, Handflaeche zu sich)."""
import numpy as np, cv2
import geom

MARKER_M = 0.030
IDS = {0: (0, 1, 2, 3), 1: (10, 11, 12, 13)}            # Seite 0 = links, 1 = rechts
SEITE = {i: s for s, ids in IDS.items() for i in ids}
MAX_GAP = 0.006                                          # Strahlabstand je Ecke (m)
KANTE_TOL = 0.25                                         # gemessene Kantenlaenge darf 25 % abweichen

_det = cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50), cv2.aruco.DetectorParameters())
_p = _det.getDetectorParameters(); _p.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX; _p.minMarkerPerimeterRate = 0.01
_det.setDetectorParameters(_p)


def erkenne(img):
    """Graubild eines Auges -> {id: Ecken (4,2) Pixel} nur fuer Armband-IDs."""
    ecken, ids, _ = _det.detectMarkers(img)
    if ids is None: return {}
    return {int(i): c.reshape(4, 2).astype(float) for i, c in zip(ids.ravel(), ecken) if int(i) in SEITE}


def marker_posen(m0, m1):
    """Erkennungen beider Augen -> {id: (Mitte (3,), R (3,3), Strahlabstand)} im Kopfraum."""
    out = {}
    for i in set(m0) & set(m1):
        d0, o0, _ = geom.rays(0, m0[i], False); d1, o1, _ = geom.rays(1, m1[i], False)
        P, gaps, front = geom.tri(o0, d0, o1, d1)
        if not (front.all() and np.isfinite(P).all() and gaps.max() < MAX_GAP): continue
        kanten = np.linalg.norm(P - np.roll(P, -1, 0), axis=1)
        if np.abs(kanten / MARKER_M - 1).max() > KANTE_TOL: continue
        x = (P[1] - P[0]) + (P[2] - P[3]); y = (P[0] - P[3]) + (P[1] - P[2])     # ArUco-Ecken: oben-li, oben-re, unten-re, unten-li
        x /= np.linalg.norm(x); y -= x * (x @ y); y /= np.linalg.norm(y); z = np.cross(x, y)
        m, R = _verfeinern(P.mean(0), np.stack([x, y, z], 1), (o0, d0), (o1, d1))
        out[i] = (m, R, float(gaps.mean()))
    return out


_LOK = np.array([[-1, 1, 0], [1, 1, 0], [1, -1, 0], [-1, -1, 0]]) * MARKER_M / 2

def _rv(w):
    th = np.linalg.norm(w)
    if th < 1e-12: return np.eye(3)
    k = w / th; K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
    return np.eye(3) + np.sin(th) * K + (1 - np.cos(th)) * K @ K

def _verfeinern(m, R, *augen, iters=8):
    """Gemeinsame Ausgleichung ueber beide Augen: starres 3-cm-Quadrat so legen, dass alle 8 Eckenstrahlen getroffen werden
    (Triangulation allein: Drehfehler P95 16 Grad im Synthetiktest, weil die Tiefe einzelner Ecken rauscht)."""
    def res(m, R):
        X = m + _LOK @ R.T; r = []
        for o, d in augen:
            v = X - o; v /= np.linalg.norm(v, axis=1, keepdims=True); r.append(np.cross(v, d).ravel())
        return np.concatenate(r)
    for _ in range(iters):
        r0 = res(m, R); J = np.zeros((r0.size, 6)); e = 1e-6
        for k in range(3):
            dm = np.zeros(3); dm[k] = e; J[:, k] = (res(m + dm, R) - r0) / e
            dw = np.zeros(3); dw[k] = e; J[:, 3 + k] = (res(m, _rv(dw) @ R) - r0) / e
        try: s = np.linalg.solve(J.T @ J + 1e-9 * np.eye(6), -J.T @ r0)
        except np.linalg.LinAlgError: break
        m = m + s[:3]; R = _rv(s[3:]) @ R
        if np.linalg.norm(s) < 1e-7: break
    return m, R

def _qmittel(Rs):
    """Mittlere Drehung mehrerer Matrizen (SVD-Projektion des Mittels)."""
    U, _, Vt = np.linalg.svd(np.mean(Rs, 0)); R = U @ Vt
    if np.linalg.det(R) < 0: U[:, -1] *= -1; R = U @ Vt
    return R


class MarkerKalib:
    """Lernt je Marker den festen Versatz Marker -> Hand (Lage pm, Drehung Rm im Markerrahmen) aus Bildern,
    in denen die Hand frisch und sicher erkannt ist. bereit(i): genug uebereinstimmende Proben."""
    N_MIN, N_MAX, STREU_M, STREU_GRAD = 8, 60, 0.012, 12.0

    def __init__(self):
        self.proben = {}                                  # id -> Liste (pm, Rm)
        self.fertig = {}                                  # id -> (pm, Rm)

    def lerne(self, i, mp, mR, hp, hR):
        L = self.proben.setdefault(i, []); L.append((mR.T @ (hp - mp), mR.T @ hR))
        if len(L) > self.N_MAX: del L[0]
        if len(L) < self.N_MIN: return
        pm = np.median([a for a, _ in L], 0); Rm = _qmittel([b for _, b in L])
        streu_p = np.median([np.linalg.norm(a - pm) for a, _ in L])
        streu_r = np.degrees(np.median([np.arccos(np.clip((np.trace(Rm.T @ b) - 1) / 2, -1, 1)) for _, b in L]))
        if streu_p < self.STREU_M and streu_r < self.STREU_GRAD: self.fertig[i] = (pm, Rm)

    def bereit(self, i): return i in self.fertig

    def hand(self, posen, seite):
        """Handlage (p, R) aus allen kalibrierten Markern dieser Seite, oder None."""
        ps, Rs = [], []
        for i, (mp, mR, _) in posen.items():
            if SEITE.get(i) == seite and i in self.fertig:
                pm, Rm = self.fertig[i]; ps.append(mp + mR @ pm); Rs.append(mR @ Rm)
        if not ps: return None
        return np.mean(ps, 0), _qmittel(Rs)


def druckbogen(pfad_pdf, dpi=300):
    """A4-Druckbogen: beide Baender (je 4 Marker 30 mm mit Kennzeichnung) + Massstab. Druck in 100 % (nicht 'an Seite anpassen')."""
    from PIL import Image, ImageDraw, ImageFont
    mm = dpi / 25.4; W, H = int(210 * mm), int(297 * mm)
    seite = Image.new("L", (W, H), 255); d = ImageDraw.Draw(seite)
    try: f = ImageFont.truetype("arial.ttf", int(4 * mm)); fk = ImageFont.truetype("arial.ttf", int(2.6 * mm))
    except OSError: f = fk = ImageFont.load_default()
    d.text((15 * mm, 10 * mm), "PSVR2 Hand-Tracking - Armband-Marker (in 100 % drucken, NICHT 'an Seite anpassen')", fill=0, font=fk)
    d.rectangle([15 * mm, 16 * mm, 115 * mm, 18 * mm], fill=0); d.text((118 * mm, 14.5 * mm), "= 100 mm (nachmessen!)", fill=0, font=fk)
    wb = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
    for s, (name, y0) in enumerate((("LINKER ARM", 30), ("RECHTER ARM", 150))):
        d.text((15 * mm, (y0 - 9) * mm), name, fill=0, font=f)
        for k, i in enumerate(IDS[s]):
            x0 = 15 + k * 46; px = int(round(MARKER_M * 1000 * mm))
            m = cv2.aruco.generateImageMarker(wb, i, px, borderBits=1)
            # 4 mm weisser Rand + duenne Schnittlinie
            d.rectangle([(x0 - 4) * mm, (y0 + 10 - 4) * mm, (x0 + 34) * mm, (y0 + 10 + 34) * mm], outline=160, width=2)
            seite.paste(Image.fromarray(m), (int(x0 * mm), int((y0 + 10) * mm)))
            # Pfeil: Oberkante des Markers zeigt zur Hand
            cx = (x0 + 15) * mm; d.polygon([(cx, (y0 + 1.5) * mm), (cx - 2.5 * mm, (y0 + 5) * mm), (cx + 2.5 * mm, (y0 + 5) * mm)], fill=0)
            d.text(((x0 + 7) * mm, (y0 + 45) * mm), f"Nr. {i}", fill=0, font=fk)
        d.text((15 * mm, (y0 + 52) * mm), "Pfeil zeigt zur HAND. Marker in aufsteigender Nummer der Reihe nach rund um das Handgelenk, ca. 2 cm hinter dem Handgelenk.",
               fill=0, font=fk)
    d.text((15 * mm, 270 * mm), "Ausschneiden (weissen Rand stehen lassen), auf Pappe kleben, Pappe auf Klett-/Stoffband. Marker flach und matt halten.",
           fill=0, font=fk)
    seite.save(pfad_pdf, "PDF", resolution=dpi)

"""Abgleich Kamerahand gegen gehaltene Sense-Controller (Mitschnitt von dienst.py).
Sucht Abschnitte, in denen der Controller wirklich in der Hand liegt (Bewegungen laufen gleich), schaetzt
  - Zeitversatz Kamera <-> Controller,
  - Griffversatz (Handgelenk im Controllerrahmen),
  - systematischen Kamerafehler im Kopfraum (Drehung, Verschiebung, Massstab)
und schreibt kamera_korrektur.json, wenn die Korrektur eindeutig hilft (sonst nur Bericht). dienst.py wendet sie beim Start an.
Aufruf: python controller_abgleich.py [mitschnitt.pkl]   (ohne: neuester)   --test: Selbsttest mit bekannter Wahrheit"""
import glob, json, os, pickle, sys, numpy as np
HIER = os.path.dirname(os.path.abspath(__file__)); ZIEL = os.path.join(HIER, "kamera_korrektur.json")
FPS = 30.0

def kabsch(P, Q, skala=True):
    mp, mq = P.mean(0), Q.mean(0); A, B = P - mp, Q - mq; U, S, Vt = np.linalg.svd(A.T @ B)
    D = np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T)) or 1]); R = Vt.T @ D @ U.T
    s = float((S * np.diag(D)).sum() / (A ** 2).sum()) if skala else 1.0
    return s, R, mq - s * R @ mp

def reihen(mit, s):
    """-> Zeiten, Hand im Kopfraum, Controller-Position und -Drehung im Kopfraum (nur Bilder mit beidem)."""
    T, W, K, RK = [], [], [], []
    for x in mit:
        o, c, h = x[2][s], x[4][s], x[3]
        if o is None or c is None or h is None: continue
        Rh, th = h; T.append(x[0]); W.append(Rh.T @ (o[0] - th)); K.append(Rh.T @ (c[1] - th)); RK.append(Rh.T @ c[0])
    return np.array(T), np.array(W), np.array(K), np.array(RK)

def raster(T, X):
    """Auf festes 30-Hz-Raster (lineare Interpolation, Luecken > 0,2 s -> NaN)."""
    g = np.arange(T[0], T[-1], 1 / FPS); Y = np.stack([np.interp(g, T, X[:, i]) for i in range(X.shape[1])], 1)
    luecke = np.interp(g, T[1:], np.diff(T)) > 0.2; Y[luecke] = np.nan; return g, Y

def versatz_zeit(T, W, K):
    """Zeitversatz (s), um den die Kamerahand dem Controller nachlaeuft: Maximum der Geschwindigkeits-Korrelation."""
    g, Wg = raster(T, W); _, Kg = raster(T, K); vW, vK = Wg[5:] - Wg[:-5], Kg[5:] - Kg[:-5]; best = (0.0, -1)   # Geschwindigkeit ueber 1/6 s (Rauschen)
    for k in range(-9, 10):
        a, b = (vW[k:], vK[:len(vK) - k]) if k >= 0 else (vW[:k], vK[-k:])
        m = np.isfinite(a).all(1) & np.isfinite(b).all(1)
        if m.sum() < 60: continue
        r = float((a[m] * b[m]).sum() / np.sqrt((a[m] ** 2).sum() * (b[m] ** 2).sum()))
        if r > best[1]: best = (k / FPS, r)
    return best

def gehalten(T, W, K, fenster=1.0, r_min=0.6, v_min=0.05):
    """Bool je Bild: im Fenster bewegen sich Hand und Controller gleich (Korrelation der Geschwindigkeiten) und der Controller bewegt sich."""
    ok = np.zeros(len(T), bool); vW = np.gradient(W, T, axis=0); vK = np.gradient(K, T, axis=0)
    for i in range(len(T)):
        m = np.abs(T - T[i]) <= fenster / 2
        if m.sum() < 10: continue
        a, b = vW[m], vK[m]; n = np.sqrt((a ** 2).sum() * (b ** 2).sum())
        ok[i] = n > 0 and (a * b).sum() / n >= r_min and np.linalg.norm(b, axis=1).mean() >= v_min
    return ok

def schaetze(W, K, RK, runden=15):
    """Modell: s*Rk*W + tk = K + RK*g  ->  (s, Rk, tk, g, Rest je Bild)."""
    g = np.median(np.einsum("nji,nj->ni", RK, W - K), 0); s, Rk, tk = 1.0, np.eye(3), np.zeros(3)
    for _ in range(runden):
        Z = K + np.einsum("nij,j->ni", RK, g); s, Rk, tk = kabsch(W, Z)
        g = np.median(np.einsum("nji,nj->ni", RK, s * W @ Rk.T + tk - K), 0)
    rest = np.linalg.norm(s * W @ Rk.T + tk - (K + np.einsum("nij,j->ni", RK, g)), axis=1)
    return s, Rk, tk, g, rest

def auswerten(mit, schreiben=True, aus=print):
    erg = {}; seiten = []
    for s, name in ((0, "links"), (1, "rechts")):
        T, W, K, RK = reihen(mit, s)
        if len(T) < 120: aus(f"{name}: zu wenig Bilder mit Hand UND Controller ({len(T)})"); continue
        lag, r = versatz_zeit(T, W, K); Tk = T - lag
        K = np.stack([np.interp(T, Tk, K[:, i]) for i in range(3)], 1)                      # Controller auf Kamerazeit
        m = gehalten(T, W, K)
        aus(f"{name}: {len(T)} Bilder, Zeitversatz {lag * 1000:+.0f} ms (Korrelation {r:.2f}), gehalten {m.sum()} Bilder ({m.mean() * 100:.0f} %)")
        if m.sum() < 300: aus(f"   zu kurz gehalten (< 10 s) - keine Schaetzung"); continue
        g0 = np.median(np.einsum("nji,nj->ni", RK[m], W[m] - K[m]), 0)
        roh = np.linalg.norm(W[m] - (K[m] + np.einsum("nij,j->ni", RK[m], g0)), axis=1)
        sk, Rk, tk, g, rest = schaetze(W[m], K[m], RK[m])
        w = float(np.degrees(np.arccos(np.clip((np.trace(Rk) - 1) / 2, -1, 1))))
        aus(f"   ohne Korrektur: Hand {np.median(roh) * 100:.1f} cm (P95 {np.percentile(roh, 95) * 100:.1f}) neben Griff+Versatz")
        aus(f"   Kamerafehler: Drehung {w:.1f} Grad, Verschiebung {np.linalg.norm(tk) * 100:.1f} cm, Massstab {sk:.3f}; "
            f"Rest danach {np.median(rest) * 100:.1f} cm (P95 {np.percentile(rest, 95) * 100:.1f}); Griffversatz {np.linalg.norm(g) * 100:.1f} cm")
        if np.linalg.norm(g) > 0.15: aus(f"   Griffversatz {np.linalg.norm(g) * 100:.0f} cm unplausibel - Controller nicht wirklich gehalten"); continue
        erg[s] = dict(s=sk, R=Rk, t=tk, n=int(m.sum()), roh=float(np.median(roh)), rest=float(np.median(rest)), w=w)
        seiten.append(s)
    if not seiten: aus("KEINE KORREKTUR: kein Abschnitt mit gehaltenem Controller. Im Test 20-30 s beide Controller halten und bewegen."); return None
    # Gemeinsame Kamerakorrektur aus beiden Seiten (gewichtet nach Bildern); nur wenn eindeutig
    n = sum(erg[s]["n"] for s in seiten); sk = sum(erg[s]["s"] * erg[s]["n"] for s in seiten) / n
    U, _, Vt = np.linalg.svd(sum(erg[s]["R"] * erg[s]["n"] for s in seiten)); Rk = U @ Vt; tk = sum(erg[s]["t"] * erg[s]["n"] for s in seiten) / n
    w = float(np.degrees(np.arccos(np.clip((np.trace(Rk) - 1) / 2, -1, 1))))
    hilft = all(erg[s]["rest"] < 0.7 * erg[s]["roh"] and erg[s]["rest"] < 0.03 for s in seiten)
    plausibel = w < 15 and abs(sk - 1) < 0.15 and np.linalg.norm(tk) < 0.10
    einig = len(seiten) < 2 or (np.degrees(np.arccos(np.clip((np.trace(erg[0]["R"].T @ erg[1]["R"]) - 1) / 2, -1, 1))) < 5
                                and np.linalg.norm(erg[0]["t"] - erg[1]["t"]) < 0.03)
    if hilft and plausibel and einig and (w > 1.0 or np.linalg.norm(tk) > 0.01 or abs(sk - 1) > 0.02):
        k = dict(skala=float(sk), R=Rk.tolist(), t=tk.tolist(), quelle="controller_abgleich", seiten=[("links", "rechts")[s] for s in seiten])
        if schreiben:
            if os.path.exists(ZIEL): os.replace(ZIEL, ZIEL + ".alt")
            json.dump(k, open(ZIEL, "w"), indent=1)
        aus(f"KORREKTUR {'GESCHRIEBEN' if schreiben else 'ERMITTELT'}: Drehung {w:.1f} Grad, Verschiebung {np.linalg.norm(tk) * 100:.1f} cm, Massstab {sk:.3f}")
        return k
    aus(f"KEINE KORREKTUR noetig/eindeutig (hilft {hilft}, plausibel {plausibel}, beide Seiten einig {einig}, Drehung {w:.1f} Grad, "
        f"Verschiebung {np.linalg.norm(tk) * 100:.1f} cm, Massstab {sk:.3f})")
    return None

def anwenden(T_kameras, pfad=ZIEL):
    """Kamera->Kopf (2x 3x4) mit der Korrektur P' = s*R*P + t versehen (Strahlen drehen, Kamerazentren skalieren/verschieben)."""
    if not os.path.exists(pfad): return T_kameras, None
    k = json.load(open(pfad)); s, R, t = k["skala"], np.array(k["R"]), np.array(k["t"])
    return [np.hstack([R @ T[:, :3], (s * R @ T[:, 3] + t)[:, None]]) for T in T_kameras], k

def selbsttest():
    """Kunstlicher Mitschnitt: Controller gehalten (mit Griffversatz), Kamera um 6 Grad / 3 cm / 5 % verfaelscht, 80 ms spaeter."""
    rng = np.random.default_rng(3); from retarget import q2m  # noqa: F401  (gleiche Umgebung wie der Dienst)
    def rot(ax, a):
        ax = np.asarray(ax, float) / np.linalg.norm(ax); K_ = np.array([[0, -ax[2], ax[1]], [ax[2], 0, -ax[0]], [-ax[1], ax[0], 0]])
        return np.eye(3) + np.sin(a) * K_ + (1 - np.cos(a)) * K_ @ K_
    Rf, tf, sf = rot([1, 0.3, 0], np.radians(6)), np.array([0.01, -0.025, 0.012]), 1.05      # Kamerafehler (Wahrheit)
    g = np.array([0.0, -0.03, 0.09]); n = 1800; t = np.arange(n) / FPS; mit = []
    for i, ti in enumerate(t):
        Rh = rot([0, 1, 0], 0.3 * np.sin(0.2 * ti)); th = np.array([0, 1.6, 0])
        c = np.array([0.15 * np.sin(1.1 * ti), -0.35 + 0.1 * np.sin(0.7 * ti), -0.4 + 0.1 * np.cos(0.9 * ti)])
        Rc = rot([np.sin(ti), 1, np.cos(0.5 * ti)], 0.8 * np.sin(0.6 * ti))
        hand_wahr = c + Rc @ g                                                          # Kopfraum
        hand_gemessen = np.linalg.inv(Rf) @ ((hand_wahr - tf) / sf) + rng.normal(0, 0.004, 3)   # Kamera liefert verfaelscht
        ti_c = ti + 0.08                                                                 # Controller-Zeitstempel 80 ms frueher gemessen
        mit.append((ti, [[], []], [None, (Rh @ hand_gemessen + th, np.zeros(4))], (Rh, th), [None, (Rh @ Rc, Rh @ c + th)]))
    # Zeitversatz: Controller-Werte gehoeren zu ti, Hand laeuft 80 ms hinterher -> Hand-Zeitstempel verschieben
    mit = [(x[0] + 0.08,) + x[1:] for x in mit]
    k = auswerten(mit, schreiben=False)
    ok = k is not None
    if ok:
        R = np.array(k["R"]); w = np.degrees(np.arccos(np.clip((np.trace(R @ Rf.T) - 1) / 2, -1, 1)))
        ok = w < 1.0 and abs(k["skala"] - sf) < 0.02 and np.linalg.norm(np.array(k["t"]) - tf) < 0.01
        print(f"Selbsttest: Drehfehler {w:.2f} Grad, Massstab {k['skala']:.3f} (Soll {sf}), Verschiebung daneben {np.linalg.norm(np.array(k['t']) - tf) * 1000:.1f} mm")
    liegend = (np.eye(3), np.array([0.2, 1.0, -0.3]))                                   # Controller liegt still auf dem Tisch
    leer = auswerten([x[:4] + ([None, liegend],) for x in mit], schreiben=False)
    ok &= leer is None
    print("SELBSTTEST", "BESTANDEN" if ok else "NICHT BESTANDEN"); return 0 if ok else 1

if __name__ == "__main__":
    if "--test" in sys.argv: sys.exit(selbsttest())
    arg = [a for a in sys.argv[1:] if not a.startswith("--")]
    pfad = arg[0] if arg else max(glob.glob(os.path.join(HIER, "aufnahmen", "mitschnitt_*.pkl")), key=os.path.getmtime)
    print("Mitschnitt:", pfad); auswerten(pickle.load(open(pfad, "rb")))

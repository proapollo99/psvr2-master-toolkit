"""Landmarken-Netz (MediaPipe handpose, ONNX) mit eigenen PSVR2-Handausschnitten nachtrainieren (Daten aus trainingsdaten.py, bleiben lokal).
Pruefung zeitlich getrennt: jeden 5. Block von 20 Ausschnitten (~5 s) lernt das Netz nie. Ergebnis nur als neue Datei; eingebaut wird es erst, wenn
es auf diesem Pruefteil besser misst. Grafikkarte nur nach Ansage (Bluescreen 2026-12-20), Last klein: kleine Stapel, Pause je Stapel.
Zusatzdaten (z. B. HOT3D-Abschnitte, nur lokal) gehen nur ins Lernen, je Stapel zur Haelfte; geprueft wird nur an PSVR2-Bildern.
Aufruf: python nachtraining.py DATENSATZ.npz [cpu|cuda] [Epochen] [ZUSATZ.npz ...] [--weiter] [--pruef=FREMD.npz]   (--weiter: vom letzten Stand; --pruef: Auswahl nach nie gelernten Fremdhaenden)"""
import os, sys, time
import cv2, numpy as np, onnx, torch
from onnx2torch import convert

HIER = os.path.dirname(os.path.abspath(__file__))
ALT = os.path.join(HIER, "modelle", "handpose_estimation_mediapipe_2023feb.onnx")
NEU = os.path.join(HIER, "modelle", "handpose_estimation_psvr2.onnx")
STAPEL, PAUSE, LR = 16, 0.02, 1e-5       # PAUSE s je Stapel: Grafikkarte nie dauerhaft voll
torch.set_num_threads(8)                 # Prozessor: hoechstens 8 der 28 Kerne, Rest bleibt fuer Spiel und Dienst

def verwackeln(b, q, r):
    """Zufaellig drehen/skalieren/verschieben, Helligkeit, Bewegungsunschaerfe (Hauptgrund der Aussetzer im Test 2026-12-21)."""
    M = cv2.getRotationMatrix2D((111.5, 111.5), r.uniform(-20, 20), r.uniform(0.9, 1.1)); M[:, 2] += r.uniform(-10, 10, 2)
    b = cv2.warpAffine(b, M, (224, 224), borderMode=cv2.BORDER_REFLECT); q = q @ M[:, :2].T + M[:, 2]
    if r.random() < 0.5:
        n = int(r.integers(3, 15)); k = np.zeros((n, n), np.float32); k[n // 2] = 1 / n
        b = cv2.filter2D(b, -1, cv2.warpAffine(k, cv2.getRotationMatrix2D(((n - 1) / 2, (n - 1) / 2), r.uniform(0, 180), 1), (n, n)))
    b = np.clip(b * r.uniform(0.7, 1.3) + r.uniform(-25, 25), 0, 255).astype(np.uint8); return b, q

def eingabe(b): return torch.from_numpy(np.repeat(b[..., None], 3, -1).astype(np.float32) / 255)   # (224,224,3) wie zur Laufzeit

def pruefe(netz, X, Q, gerät):
    """-> mittlerer Punktfehler (px im 224er-Ausschnitt), Anteil Praesenz >= 0,7"""
    netz.eval(); f, p = [], []
    with torch.no_grad():
        for i in range(0, len(X), 64):
            o = netz(torch.stack([eingabe(b) for b in X[i:i + 64]]).to(gerät))
            lm = o[0].reshape(-1, 21, 3)[:, :, :2].cpu().numpy(); f.append(np.linalg.norm(lm - Q[i:i + 64], axis=2).mean(1)); p.append(o[1].reshape(-1).cpu().numpy())
    return float(np.concatenate(f).mean()), float((np.concatenate(p) >= 0.7).mean())

def pruefe_nan(netz, X, Q, gerät):
    """-> mittlerer Punktfehler nur ueber vorhandene Sollpunkte (NaN = fehlt)"""
    netz.eval(); f = []
    with torch.no_grad():
        for i in range(0, len(X), 64):
            lm = netz(torch.stack([eingabe(b) for b in X[i:i + 64]]).to(gerät))[0].reshape(-1, 21, 3)[:, :, :2].cpu().numpy(); f.append(np.linalg.norm(lm - Q[i:i + 64], axis=2).ravel())
    f = np.concatenate(f); return float(f[np.isfinite(f)].mean())

def main(daten, gerät="cpu", epochen=20, *zusatz, weiter=False, pruef=None):
    d = np.load(daten); X, Q = d["bild"], d["punkte"].astype(np.float32)
    pr = (np.arange(len(X)) // 20) % 5 == 4                         # jeder 5. Zeitblock (~5 s) nur zum Pruefen: alle Testschritte in beiden Teilen
    X, Q = np.concatenate([X[~pr], X[pr]]), np.concatenate([Q[~pr], Q[pr]]); n = int((~pr).sum())
    L = d["leer"]; lp = (np.arange(len(L)) // 40) % 5 == 4; LL, LP = L[~lp], L[lp]   # Ausschnitte ohne Hand: Praesenz muss 0 bleiben
    ZX = np.concatenate([np.load(z)["bild"] for z in zusatz]) if zusatz else X[:0]; ZQ = np.concatenate([np.load(z)["punkte"] for z in zusatz]).astype(np.float32) if zusatz else Q[:0]
    netz = convert(onnx.load(ALT)).to(gerät); r = np.random.default_rng(0)
    fa = lambda: pruefe(netz, LP, np.zeros((len(LP), 21, 2), np.float32), gerät)[1]   # Fehlalarme: Praesenz >= 0,7 ohne Hand
    if pruef: dp = np.load(pruef); PX, PQ = dp["bild"][::10], dp["punkte"][::10].astype(np.float32)
    fremd = lambda: pruefe_nan(netz, PX, PQ, gerät) if pruef else 0.0   # nie gelernte Fremdhaende mit echten Sollpunkten
    alt = (*pruefe(netz, X[n:], Q[n:], gerät), fa(), fremd()); print(f"vorher: Fremd {alt[3]:.2f} px, Fehler {alt[0]:.2f} px, Praesenz {100 * alt[1]:.0f} %, Fehlalarm {100 * alt[2]:.1f} %  ({n} Lernbilder, {len(X) - n} Pruefbilder, {len(LL)}/{len(LP)} ohne Hand)", flush=True)
    if weiter: netz = convert(onnx.load(NEU)).to(gerät); best = (*pruefe(netz, X[n:], Q[n:], gerät), fa(), fremd()); print(f"Start vom letzten Stand: {best[0]:.2f} px, Fremd {best[3]:.2f} px, {len(ZX)} Zusatzbilder", flush=True)
    else: best = alt
    eigen_max = best[0] + 0.1                                       # mit Fremd-Pruefmenge: eigene Pseudo-Sollpunkte duerfen nur 0,1 px schlechter werden
    opt = torch.optim.Adam(netz.parameters(), LR)
    for ep in range(epochen):
        netz.train(); z = time.perf_counter()
        for i in range(0, n, STAPEL):
            h = STAPEL // 2 if len(ZX) else STAPEL                     # mit Zusatzdaten: halb eigene, halb fremde Haende
            paar = [verwackeln(X[k], Q[k], r) for k in r.permutation(n)[:h]] + [verwackeln(ZX[k], ZQ[k], r) for k in r.integers(0, len(ZX), STAPEL - h)] if len(ZX) else [verwackeln(X[k], Q[k], r) for k in r.permutation(n)[:h]]
            leer = [verwackeln(LL[k], np.zeros((21, 2)), r)[0] for k in r.integers(0, len(LL), STAPEL // 2)]
            o = netz(torch.stack([eingabe(b) for b, _ in paar] + [eingabe(b) for b in leer]).to(gerät)); lm = o[0].reshape(-1, 21, 3)[:STAPEL, :, :2]
            pz = o[1].reshape(-1).clamp(1e-4, 1 - 1e-4); ziel = torch.cat([torch.ones(STAPEL), torch.zeros(len(leer))]).to(gerät)
            zq = torch.from_numpy(np.stack([q for _, q in paar]).astype(np.float32)).to(gerät); ok = torch.isfinite(zq)   # fehlende Punkte (NaN) zaehlen nicht
            loss = (lm - zq.nan_to_num())[ok].abs().mean() + torch.nn.functional.binary_cross_entropy(pz, ziel)
            opt.zero_grad(); loss.backward(); opt.step(); time.sleep(PAUSE)
        e = (*pruefe(netz, X[n:], Q[n:], gerät), fa(), fremd()); print(f"Epoche {ep + 1}: Fremd {e[3]:.2f} px, Fehler {e[0]:.2f} px, Praesenz {100 * e[1]:.0f} %, Fehlalarm {100 * e[2]:.1f} %  ({time.perf_counter() - z:.0f} s)", flush=True)
        besser = (e[3] < best[3] and e[0] <= eigen_max) if pruef else e[0] < best[0]
        if besser and e[1] >= alt[1] - 0.01 and e[2] <= alt[2] + 0.01:   # Zwischenstand: nur wenn genauer, nicht seltener erkannt, nicht mehr Fehlalarme
            best = e; netz.eval()
            torch.onnx.export(netz.cpu(), (eingabe(X[0])[None],), NEU, input_names=["input_1"], output_names=["Identity", "Identity_1", "Identity_2", "Identity_3"], opset_version=17, dynamo=False)
            netz.to(gerät); print("  gesichert:", NEU, flush=True)
    print(f"Ergebnis: vorher {alt[0]:.2f} px / {100 * alt[1]:.0f} % / {100 * alt[2]:.1f} %, bestes {best[0]:.2f} px / {100 * best[1]:.0f} % / {100 * best[2]:.1f} %")

if __name__ == "__main__":
    a = [x for x in sys.argv[1:] if not x.startswith("--")]
    pr = [x.split("=", 1)[1] for x in sys.argv[1:] if x.startswith("--pruef=")]
    main(a[0], *(a[1:2] or ["cpu"]), *[int(x) for x in a[2:3]], *a[3:], weiter="--weiter" in sys.argv, pruef=pr[0] if pr else None)

"""Abspielmodus (2026-12-14): spielt einen Mitschnitt (echte Handerkennungen beider Augen + Kopfpose) in Echtzeit durch dieselbe
Kette wie dienst.py (Tracker -> Formwahl -> Absinken -> Feed) in den Treiber. Die Haende werden relativ zum Kopf der Aufnahme
an den AKTUELLEN Kopf gehaengt - so sieht ein Spiel die aufgezeichneten Haende, ohne dass jemand das Headset traegt.
Der Live-Dienst darf dabei NICHT laufen (gleicher Feed). Aufruf: python abspielen.py mitschnitt.pkl [von_s] [bis_s] [--schleife]"""
import sys, time, mmap, pickle, numpy as np, openvr
import geom, handposen, dienst
from tracker import Tracker
from retarget import q2m, m2q


def umhaengen(o, A):
    """Pose o (Welt der Aufnahme) mit A = H_jetzt * H_aufnahme^-1 (4x4) an den aktuellen Kopf haengen."""
    if o is None: return None
    o = dict(o); o["pos"] = A[:3, :3] @ np.asarray(o["pos"], float) + A[:3, 3]
    o["quat"] = np.asarray(m2q(A[:3, :3] @ q2m(o["quat"])), float); return o


def main(argv):
    pfad = argv[0]; von = float(argv[1]) if len(argv) > 1 and not argv[1].startswith("--") else 0.0
    bis = float(argv[2]) if len(argv) > 2 and not argv[2].startswith("--") else 1e9; schleife = "--schleife" in argv
    M = [m for m in pickle.load(open(pfad, "rb")) if m[3] is not None]
    t0r = M[0][0]; M = [m for m in M if von <= m[0] - t0r <= bis]
    vs = openvr.init(openvr.VRApplication_Background)
    arr = (openvr.HmdMatrix34_t * 2)(); import ctypes
    vs.getArrayTrackedDeviceProperty(0, openvr.Prop_CameraToHeadTransforms_Matrix34_Array, openvr.k_unHmdMatrix34PropertyTag, arr, ctypes.sizeof(arr))
    geom.T = [np.array([[arr[i].m[r][c] for c in range(4)] for r in range(3)]) for i in range(2)]
    import controller_abgleich; geom.T, _ = controller_abgleich.anwenden(geom.T)
    mm = mmap.mmap(-1, dienst.FEED_SIZE, tagname=dienst.FEED_NAME); seq = 0; runde = 0
    # --blick G: Haende im Kopfraum um G Grad nach oben drehen (Aufnahme: Haende ~30 Grad unter der Blickrichtung) -> Bildmitte
    g = np.radians(float(argv[argv.index("--blick") + 1])) if "--blick" in argv else 0.0
    global BLICK; BLICK = np.eye(4); BLICK[1:3, 1:3] = [[np.cos(g), -np.sin(g)], [np.sin(g), np.cos(g)]]
    fl = dienst.flags_von({"modus": "haende", "aussehen": "quest3"})
    while True:
        tr = Tracker(); form = [handposen.Formwahl("left"), handposen.Formwahl("right")]; sink = [None, None]
        start = time.perf_counter(); n_frisch = [0, 0]
        for tc, found, _, kp, _ in M:
            warte = start + (tc - M[0][0]) - time.perf_counter()
            if warte > 0: time.sleep(warte)
            Rk, tk = np.asarray(kp[0]), np.asarray(kp[1])
            out = tr.update(found, tc, Rk, tk)
            frisch = [out[s] is not None and tr.gueltig[s] >= tc - 1e-9 for s in (0, 1)]
            out = [o if o is None or frisch[s] or tc - tr.gueltig[s] < 0.15 else dict(o, pinch=0.0, grip=0.0) for s, o in enumerate(out)]
            out = dienst.absinken(out, frisch, Rk, tk, tc, sink)
            cur = vs.getDeviceToAbsoluteTrackingPose(openvr.TrackingUniverseRawAndUncalibrated, 0, 1)[0]
            H = np.vstack([dienst.m34(cur.mDeviceToAbsoluteTracking.m), [0, 0, 0, 1]])
            Hr = np.eye(4); Hr[:3, :3], Hr[:3, 3] = Rk, tk
            A = H @ BLICK @ np.linalg.inv(Hr)
            teile = []
            for s in (0, 1):
                var = form[s].update(out[s]["lm"] if frisch[s] else None, out[s].get("p2d") if frisch[s] else None) << 16
                n_frisch[s] += frisch[s]; teile.append(dienst.blob(umhaengen(out[s], A), var))
            seq += 1; dienst.schreibe(mm, seq, teile, time.perf_counter() - 0.03, fl)
        runde += 1; print(f"Runde {runde}: {len(M)} Bilder, {M[-1][0] - M[0][0]:.0f} s, frisch L/R {n_frisch}", flush=True)
        if not schleife: break
    seq += 1; dienst.schreibe(mm, seq, [dienst.blob(None), dienst.blob(None)], time.perf_counter(), fl)
    openvr.shutdown()


if __name__ == "__main__":
    main(sys.argv[1:])

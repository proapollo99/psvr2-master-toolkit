"""An- und Abmelden der Kamerahaende im echten SteamVR, ohne Headset auf dem Kopf (Dienst AUS, Treiber psvr2hands AN).
Synthetische Haende in den Feed; protokolliert Verbindung und Handrollen. Aufruf: pruef_anmeldung.py [Durchgaenge] [--controller]
--controller: beide Sense-Controller muessen an sein; prueft, wer die Handrollen hat (ohne und mit Vorrang)."""
import os, sys, time, numpy as np, openvr
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import dienst, pruef_live as pl

class Feed(pl.Feed):
    hf = 0
    def lauf(self):
        seq = int(time.time()) & 0xFFFFF
        while not self.stop:
            seq += 1; o = [dict(h, pos=h["pos"] + np.array([1e-4 * (seq % 2), 0, 0])) for h in self.out]
            dienst.schreibe(self.mm, seq, [dienst.blob(x, self.hf) for x in o], time.perf_counter(), 0); time.sleep(1 / 60)
        dienst.schreibe(self.mm, seq + 1, [dienst.blob(None), dienst.blob(None)], time.perf_counter(), 0)

def main():
    n = next((int(a) for a in sys.argv[1:] if a.isdigit()), 5); ctrl = "--controller" in sys.argv
    vs = openvr.init(openvr.VRApplication_Background); ok = True
    an = lambda: [vs.isTrackedDeviceConnected(i) for _, i in sorted(pl.geraete(vs)[1].items())]
    def rollen():
        s, h = pl.geraete(vs); r = [vs.getTrackedDeviceIndexForControllerRole(k) for k in (1, 2)]
        return ["Sense" if x == s.get(k) else "Kamerahand" if x == h.get(k) else "keins" for k, x in enumerate(r)]
    def bis(bed, s):
        t = time.perf_counter()
        while not bed():
            if time.perf_counter() - t > s: return None
            time.sleep(0.02)
        return time.perf_counter() - t
    out = [pl.synth(s, np.eye(3), np.array([0, 1.2, 0])) for s in ("left", "right")]
    try:
        print("vorher: Haende", an(), "Rollen", rollen(), flush=True); ok &= pl.m("ohne Handtracking keine Kamerahand verbunden", not any(an()))
        for k in range(n):
            f = Feed(out); a = bis(lambda: an() == [True, True], 10); time.sleep(1.5); r = rollen(); rv = None
            if ctrl:
                f.hf = dienst.VORRANG; t = bis(lambda: rollen() == ["Kamerahand"] * 2, 5); rv = (rollen(), t)
                f.hf = 0; t = bis(lambda: rollen() == ["Sense"] * 2, 5); rv += (rollen(), t)
            f.zu(); b = bis(lambda: not any(an()), 10); time.sleep(0.5); r2 = rollen()
            ok &= pl.m(f"Durchgang {k + 1}: an nach {a and round(a, 2)} s, ab nach {b and round(b, 2)} s, Rollen an {r}, aus {r2}", a is not None and b is not None)
            if ctrl: ok &= pl.m("  Rollen bleiben bei den Controllern", r == r2 == ["Sense"] * 2); ok &= pl.m(f"  mit Vorrang {rv[0]} nach {rv[1]} s, danach {rv[2]} nach {rv[3]} s", rv[1] is not None and rv[3] is not None)
        ev = 0; e = openvr.VREvent_t()
        while vs.pollNextEvent(e): ev += e.eventType in (openvr.VREvent_TrackedDeviceActivated, openvr.VREvent_TrackedDeviceDeactivated)
        print("SteamVR-Ereignisse Geraet an/ab:", ev)
    finally: openvr.shutdown()
    print("ERGEBNIS:", "BESTANDEN" if ok else "NICHT BESTANDEN"); return 0 if ok else 1

if __name__ == "__main__": sys.exit(main())
